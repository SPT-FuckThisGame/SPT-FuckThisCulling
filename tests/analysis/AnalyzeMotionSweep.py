"""Summarize and compare scripted motion / scope-sweep runs (standard library only).

Usage: python tests/analysis/AnalyzeMotionSweep.py RUN_DIR [RUN_DIR_B] [--summary FILE] [--csv FILE]
                                                   [--min-clear-points N] [--allow-mismatch]
       python tests/analysis/AnalyzeMotionSweep.py --self-test

RUN_DIR is a directory written by tests/measurement/RunMotionSweep.cs (frames.csv, episodes.csv,
motion-sweep.metadata.txt, script.txt). With two directories the second is compared against the first
(B - A). Existing --summary/--csv outputs are never replaced.

Definitions (see docs/development.md "Scripted motion and scope-sweep measurement"):
  missed renderer  FTC-owned-hidden renderer that the physics line-of-sight oracle calls visible in the FPS/optic
                   frustum at the pose rendered that frame (a proxy, not rendered-pixel truth).
  episode          maximal run of such frames for one renderer.
  reveal latency   revealed episodes only: frames/ms from the first oracle-visible frame until FTC released the
                   renderer. Resolved/stopped/identity episodes are censored and are never latency samples.
Unavailable values (-1, NaN, empty) are excluded and counted, never treated as zero.
"""
import argparse
import collections
import csv
import io
import math
import pathlib
import sys
import tempfile

SCHEMA = 'motion-sweep-1'
COMPARE_KEYS = (
    'script.sha256', 'seed', 'location', 'arg.oracle', 'arg.oracleMaxDistance', 'arg.pointCap',
    'arg.minClearPoints', 'arg.resolveFrames', 'script.unavailable',
)
PROVENANCE_KEYS = (
    'mvid', 'assembly.sha256', 'runtime.fuckthisculling.sha256', 'installedConfig.sha256', 'overrides', 'seed',
    'script.sha256', 'location', 'originalPosition', 'originalRotation', 'camera', 'unity', 'device', 'settled',
    'finish.reason', 'rows.measured', 'totals.candidateOverflowFrames', 'totals.oracleMs',
)
AGE_BUCKETS = ((0, 0), (1, 1), (2, 2), (3, 4), (5, 8), (9, None))


def percentile(sorted_values, fraction):
    if not sorted_values:
        return None
    position = (len(sorted_values) - 1) * fraction
    low = int(position)
    high = min(low + 1, len(sorted_values) - 1)
    return sorted_values[low] + (sorted_values[high] - sorted_values[low]) * (position - low)


def available(value):
    return value is not None and math.isfinite(value) and value >= 0


def parse(text):
    if text is None:
        return None
    text = text.strip()
    if not text:
        return None
    try:
        value = float(text)
    except ValueError:
        return None
    return value if math.isfinite(value) and value >= 0 else None


def dist(values):
    values = list(values)
    valid = sorted(v for v in values if available(v))
    return dict(count=len(valid), missing=len(values) - len(valid),
                mean=(sum(valid) / len(valid)) if valid else None,
                p50=percentile(valid, .5), p95=percentile(valid, .95), p99=percentile(valid, .99),
                max=valid[-1] if valid else None)


def read_metadata(path):
    meta = {}
    with open(path, encoding='utf-8') as stream:
        for line in stream:
            line = line.rstrip('\r\n')
            if '=' in line:
                key, value = line.split('=', 1)
                meta.setdefault(key, value)
    return meta


def read_csv(path):
    with open(path, encoding='utf-8', newline='') as stream:
        return list(csv.DictReader(stream))


def read_run(directory):
    directory = pathlib.Path(directory)
    meta_path = directory / 'motion-sweep.metadata.txt'
    for name in ('frames.csv', 'episodes.csv'):
        if not (directory / name).is_file():
            raise SystemExit('%s: missing %s (did the run finish? see MotionSweepStatus)' % (directory, name))
    if not meta_path.is_file():
        raise SystemExit('%s: missing motion-sweep.metadata.txt' % directory)
    meta = read_metadata(meta_path)
    if meta.get('schema') != SCHEMA:
        raise SystemExit('%s: unsupported schema %r (expected %s)' % (directory, meta.get('schema'), SCHEMA))
    frames = read_csv(directory / 'frames.csv')
    episodes = read_csv(directory / 'episodes.csv')
    order = []
    script = directory / 'script.txt'
    if script.is_file():
        for line in script.read_text(encoding='utf-8').splitlines():
            parts = line.split('|')
            if len(parts) > 2 and parts[0].isdigit():
                order.append(parts[1])
    for row in frames:
        if row['measured'] == '1' and row['segment'] not in order:
            order.append(row['segment'])
    return dict(directory=str(directory), meta=meta, frames=frames, episodes=episodes, order=order)


def summarize_segment(frames, episodes, min_clear):
    """frames: measured frame rows of one segment; episodes: episodes that started in it."""
    out = {}
    out['frames'] = len(frames)
    frame_ms = [parse(r['frameMs']) for r in frames]
    out['frameMs'] = dist(frame_ms)
    out['ownedCount'] = dist(parse(r['ownedCount']) for r in frames)
    out['resultAge'] = dist(parse(r['resultAge']) for r in frames)
    ages = [parse(r['resultAge']) for r in frames]
    valid_ages = [int(a) for a in ages if available(a)]
    buckets = {}
    for low, high in AGE_BUCKETS:
        label = '%d' % low if high == low else ('%d+' % low if high is None else '%d-%d' % (low, high))
        count = sum(1 for a in valid_ages if a >= low and (high is None or a <= high))
        buckets[label] = count / len(valid_ages) if valid_ages else None
    out['resultAgeShare'] = buckets
    oracle_rows = [r for r in frames if r['oracle'] == '1']
    out['oracleFrames'] = len(oracle_rows)
    out['oracleUnavailableFrames'] = len(frames) - len(oracle_rows)
    missed = [parse(r['missedAny']) for r in oracle_rows]
    out['missedPerFrame'] = dist(missed)
    valid_missed = [m for m in missed if available(m)]
    out['missedFramesShare'] = (sum(1 for m in valid_missed if m > 0) / len(valid_missed)) if valid_missed else None
    out['missedRendererFrames'] = sum(valid_missed) if valid_missed else None
    out['missedFps'] = sum(v for v in (parse(r['missedFps']) for r in oracle_rows) if available(v)) if oracle_rows else None
    out['missedOptic'] = sum(v for v in (parse(r['missedOptic']) for r in oracle_rows) if available(v)) if oracle_rows else None
    out['inFrustumHidden'] = dist(parse(r['inFrustumHidden']) for r in oracle_rows)
    out['candidateOverflowFrames'] = sum(1 for r in oracle_rows if (parse(r['candidateOverflow']) or 0) > 0)
    out['hidesSet'] = sum(v for v in (parse(r['newHidesSet']) for r in frames) if available(v))
    out['revealsSet'] = sum(v for v in (parse(r['revealsSet']) for r in frames) if available(v))
    out['hideTransitions'] = sum(v for v in (parse(r['hideTransitionsDelta']) for r in frames) if available(v))
    out['restoreTransitions'] = sum(v for v in (parse(r['restoreTransitionsDelta']) for r in frames) if available(v))
    out['aimingShare'] = (sum(1 for r in frames if r['aiming'] == '1') / len(frames)) if frames else None
    out['opticLiveShare'] = (sum(1 for r in frames if r['opticLive'] == '1') / len(frames)) if frames else None
    rot = dist(parse(r['rotDeltaDeg']) for r in frames)
    out['rotDegPerFrame'] = rot
    kept = [e for e in episodes if (parse(e['maxClearPoints']) or 0) >= min_clear]
    out['episodesFilteredByClearPoints'] = len(episodes) - len(kept)
    kinds = collections.Counter(e['endKind'] for e in kept)
    out['episodes'] = len(kept)
    for kind in ('revealed', 'resolved', 'identity', 'stopped'):
        out['episodes.' + kind] = kinds.get(kind, 0)
    starts = collections.Counter(e['startKind'] for e in kept)
    out['episodes.hide-created'] = starts.get('hide-created', 0)
    out['episodes.became-visible'] = starts.get('became-visible', 0)
    revealed = [e for e in kept if e['endKind'] == 'revealed']
    out['latencyFrames'] = dist(parse(e['latencyFrames']) for e in revealed)
    out['latencyMs'] = dist(parse(e['latencyMs']) for e in revealed)
    out['revealVisibleFrames'] = dist(parse(e['visibleFrames']) for e in revealed)
    out['episodeResultAgeStart'] = dist(parse(e['resultAgeAtStart']) for e in kept)
    out['episodeResultAgeMax'] = dist(parse(e['resultAgeMax']) for e in kept)
    out['episodeResultAgeEnd'] = dist(parse(e['resultAgeAtEnd']) for e in revealed)
    out['episodeStartDistance'] = dist(parse(e['startDistance']) for e in kept)
    return out


def summarize_run(run, min_clear):
    frames_by_segment = collections.defaultdict(list)
    for row in run['frames']:
        if row['measured'] == '1':
            frames_by_segment[row['segment']].append(row)
    episodes_by_segment = collections.defaultdict(list)
    for episode in run['episodes']:
        if episode['measured'] == '1':
            episodes_by_segment[episode['startSegment']].append(episode)
    result = collections.OrderedDict()
    for segment in run['order']:
        if segment in frames_by_segment:
            result[segment] = summarize_segment(frames_by_segment[segment], episodes_by_segment.get(segment, []), min_clear)
    total_frames = [r for rows in frames_by_segment.values() for r in rows]
    total_episodes = [e for rows in episodes_by_segment.values() for e in rows]
    result['ALL'] = summarize_segment(total_frames, total_episodes, min_clear)
    return result


def fmt(value, digits=3):
    if value is None:
        return 'n/a'
    if isinstance(value, float):
        return ('%.' + str(digits) + 'f') % value
    return str(value)


def stat(entry, key, which):
    value = entry.get(key)
    return value.get(which) if isinstance(value, dict) else value


# (label, metric key, stat) shown in the per-segment and comparison tables.
TABLE = (
    ('frames', 'frames', None),
    ('owned mean', 'ownedCount', 'mean'),
    ('oracle frames', 'oracleFrames', None),
    ('missed frames share', 'missedFramesShare', None),
    ('missed/frame mean', 'missedPerFrame', 'mean'),
    ('missed/frame p95', 'missedPerFrame', 'p95'),
    ('missed/frame max', 'missedPerFrame', 'max'),
    ('missed renderer-frames', 'missedRendererFrames', None),
    ('episodes', 'episodes', None),
    ('  revealed', 'episodes.revealed', None),
    ('  resolved (censored)', 'episodes.resolved', None),
    ('  stopped (censored)', 'episodes.stopped', None),
    ('  hide-created', 'episodes.hide-created', None),
    ('  became-visible', 'episodes.became-visible', None),
    ('latency frames p50', 'latencyFrames', 'p50'),
    ('latency frames p95', 'latencyFrames', 'p95'),
    ('latency frames p99', 'latencyFrames', 'p99'),
    ('latency frames max', 'latencyFrames', 'max'),
    ('latency ms p50', 'latencyMs', 'p50'),
    ('latency ms p95', 'latencyMs', 'p95'),
    ('latency ms max', 'latencyMs', 'max'),
    ('ResultAge p50', 'resultAge', 'p50'),
    ('ResultAge p95', 'resultAge', 'p95'),
    ('ResultAge p99', 'resultAge', 'p99'),
    ('ResultAge max', 'resultAge', 'max'),
    ('hides (set diff)', 'hidesSet', None),
    ('reveals (set diff)', 'revealsSet', None),
    ('hide transitions (engine)', 'hideTransitions', None),
    ('restore transitions (engine)', 'restoreTransitions', None),
)


def rows_for_csv(label, summary):
    rows = []
    for segment, entry in summary.items():
        for key, value in entry.items():
            if isinstance(value, dict):
                for which, inner in value.items():
                    rows.append((label, segment, key, which, inner))
            else:
                rows.append((label, segment, key, '', value))
    return rows


def report_run(label, run, summary, out):
    meta = run['meta']
    out.append('== run %s: %s' % (label, run['directory']))
    for key in PROVENANCE_KEYS:
        out.append('   %s=%s' % (key, meta.get(key, 'unavailable')))
    warnings = []
    if meta.get('finish.reason') != 'script complete':
        warnings.append('run did not complete its script (finish.reason=%s)' % meta.get('finish.reason'))
    if meta.get('settled') != 'True':
        warnings.append('owned count did not settle before the script started (settled=%s)' % meta.get('settled'))
    if meta.get('errors'):
        warnings.append('run recorded errors: ' + meta['errors'][:200])
    if meta.get('script.unavailable', 'none') != 'none':
        warnings.append('segments skipped: ' + meta['script.unavailable'])
    overflow = summary['ALL']['candidateOverflowFrames']
    if overflow:
        warnings.append('%d frame(s) exceeded maxCandidates; farthest candidates were untested (missed counts are a lower bound)' % overflow)
    if summary['ALL']['oracleFrames'] == 0:
        warnings.append('no oracle rows: missed/latency metrics are unavailable, not zero')
    set_h, eng_h = summary['ALL']['hidesSet'], summary['ALL']['hideTransitions']
    set_r, eng_r = summary['ALL']['revealsSet'], summary['ALL']['restoreTransitions']
    if eng_h != set_h or eng_r != set_r:
        warnings.append('hide/reveal set-diff (%s/%s) differs from engine transition counters (%s/%s): same-frame hide+restore or restoreAll bursts are not distinguishable per renderer'
                        % (set_h, set_r, eng_h, eng_r))
    for warning in warnings:
        out.append('   WARNING: ' + warning)
    out.append('')
    header = '%-30s' % 'segment' + ''.join('%18s' % name for name in summary)
    out.append(header)
    for label_text, key, which in TABLE:
        cells = ''.join('%18s' % fmt(stat(entry, key, which)) for entry in summary.values())
        out.append('%-30s' % label_text + cells)
    out.append('ResultAge share by bucket (ALL): ' + ', '.join('%s=%s' % (k, fmt(v)) for k, v in summary['ALL']['resultAgeShare'].items()))
    out.append('')


def compare_meta(a, b):
    problems = []
    for key in COMPARE_KEYS:
        if a['meta'].get(key) != b['meta'].get(key):
            problems.append('%s differs: A=%s B=%s' % (key, a['meta'].get(key), b['meta'].get(key)))
    return problems


def report_compare(a, b, sa, sb, out):
    out.append('== comparison B - A (descriptive; Editor diagnostic, not a performance claim)')
    differing = [k for k in PROVENANCE_KEYS if a['meta'].get(k) != b['meta'].get(k)]
    out.append('   provenance keys that differ: ' + (', '.join(differing) if differing else 'none'))
    segments = [s for s in sa if s in sb]
    only = [s for s in list(sa) + list(sb) if s not in segments]
    if only:
        out.append('   segments present in only one run (not compared): ' + ', '.join(sorted(set(only))))
    out.append('')
    for segment in segments:
        out.append('-- %s' % segment)
        out.append('%-30s%14s%14s%14s' % ('metric', 'A', 'B', 'B-A'))
        for label_text, key, which in TABLE:
            va, vb = stat(sa[segment], key, which), stat(sb[segment], key, which)
            delta = (vb - va) if isinstance(va, (int, float)) and isinstance(vb, (int, float)) else None
            out.append('%-30s%14s%14s%14s' % (label_text, fmt(va), fmt(vb), fmt(delta)))
        out.append('')


def analyze(paths, min_clear, allow_mismatch):
    runs = [read_run(p) for p in paths]
    summaries = [summarize_run(r, min_clear) for r in runs]
    out = ['Motion sweep analysis; min clear points for episodes=%d' % min_clear, '']
    for index, (run, summary) in enumerate(zip(runs, summaries)):
        report_run('AB'[index], run, summary, out)
    csv_rows = []
    for index, summary in enumerate(summaries):
        csv_rows.extend(rows_for_csv('AB'[index], summary))
    status = 0
    if len(runs) == 2:
        problems = compare_meta(runs[0], runs[1])
        if problems:
            out.append('COMPARISON MISMATCH:')
            out.extend('   ' + p for p in problems)
            out.append('')
            if not allow_mismatch:
                out.append('Refusing to compare runs with different script/oracle/map provenance (use --allow-mismatch for diagnosis only).')
                status = 2
        if status == 0:
            report_compare(runs[0], runs[1], summaries[0], summaries[1], out)
    return '\n'.join(out) + '\n', csv_rows, status


def write_new(path, text):
    path = pathlib.Path(path)
    with open(path, 'x', encoding='utf-8', newline='') as stream:
        stream.write(text)


def write_csv_new(path, rows):
    buffer = io.StringIO()
    writer = csv.writer(buffer, lineterminator='\n')
    writer.writerow(('run', 'segment', 'metric', 'stat', 'value'))
    for row in rows:
        writer.writerow(['' if v is None else v for v in row])
    write_new(path, buffer.getvalue())


# ---- self test ---------------------------------------------------------------------------------------------------

FRAME_FIELDS = ('row,frame,scriptFrame,segment,segmentFrame,measured,frameMs,cumMs,camX,camY,camZ,camYawDeg,camPitchDeg,rotDeltaDeg,posDeltaM,fov,'
                'cmdYawOffsetDeg,tilt,smoothedTilt,aiming,opticLive,opticFov,zoomFov,mode,rejection,resultAge,ownedCount,newHidesSet,revealsSet,'
                'hideTransitionsDelta,restoreTransitionsDelta,submittedDelta,acceptedDelta,rejectedDelta,oracle,inFrustumHidden,candidates,'
                'candidateOverflow,missedFps,missedOptic,missedAny,newEpisodes,episodesRevealed,episodesResolved,openEpisodes,oracleMs').split(',')
EPISODE_FIELDS = ('episode,entry,rendererId,rendererName,kind,disabledHide,startRow,startFrame,startScriptFrame,startSegment,measured,endRow,endFrame,'
                  'endKind,latencyFrames,latencyMs,visibleFrames,spanFrames,startKind,hiddenFramesBeforeStart,startDistance,startVisFps,startVisOptic,'
                  'opticLiveAtStart,aimingAtStart,maxClearPoints,resultAgeAtStart,resultAgeMax,resultAgeAtEnd,rotDegPerFrameAtStart').split(',')


def write_synthetic(directory, label, sha, latency_scale, oracle=1, reason='script complete'):
    directory = pathlib.Path(directory)
    directory.mkdir(parents=True)
    segments = [('strafe-slow', 10), ('ads-enter-1', 6)]
    with open(directory / 'frames.csv', 'w', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, FRAME_FIELDS, restval='0')
        writer.writeheader()
        row = 0
        for _ in range(3):  # three warmup rows must be ignored
            writer.writerow(dict(row=row, frame=row, measured=0, segment='warmup', resultAge=99, oracle=oracle, missedAny=50, ownedCount=10))
            row += 1
        for name, count in segments:
            for index in range(count):
                miss = (2 if index in (2, 3) else 0) if name == 'strafe-slow' else (1 if index == 4 else 0)
                writer.writerow(dict(row=row, frame=row, scriptFrame=index, segment=name, segmentFrame=index, measured=1, frameMs=10 + index,
                                     resultAge=index % 4, ownedCount=100, newHidesSet=1, revealsSet=1, hideTransitionsDelta=1, restoreTransitionsDelta=1,
                                     oracle=oracle, inFrustumHidden=5 if oracle else -1, candidates=5 if oracle else -1, candidateOverflow=0 if oracle else -1,
                                     missedFps=miss if oracle else -1, missedOptic=0 if oracle else -1, missedAny=miss if oracle else -1,
                                     aiming=1 if name.startswith('ads') else 0, opticLive=1 if name.startswith('ads') and index > 1 else 0, rotDeltaDeg=1.5))
                row += 1
    with open(directory / 'episodes.csv', 'w', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, EPISODE_FIELDS, restval='0')
        writer.writeheader()
        for number, (segment, kind, frames, started, clear) in enumerate((
                ('strafe-slow', 'revealed', 2 * latency_scale, 'became-visible', 4), ('strafe-slow', 'revealed', 4 * latency_scale, 'hide-created', 4),
                ('strafe-slow', 'resolved', -1, 'became-visible', 1), ('ads-enter-1', 'revealed', 6 * latency_scale, 'became-visible', 2),
                ('warmup', 'revealed', 77, 'became-visible', 4))):
            writer.writerow(dict(episode=number, entry=number, rendererId=number, rendererName='r%d' % number, startSegment=segment,
                                 measured=0 if segment == 'warmup' else 1, endKind=kind, latencyFrames=frames, latencyMs=(frames * 10.0 if frames >= 0 else -1),
                                 visibleFrames=max(frames, 1), startKind=started, maxClearPoints=clear, resultAgeAtStart=1, resultAgeMax=3, resultAgeAtEnd=2,
                                 startDistance=10.5))
    (directory / 'script.txt').write_text('script=motion-sweep-v1\n0|strafe-slow|strafe|frames=10\n1|ads-enter-1|ads|frames=6\n', encoding='utf-8')
    (directory / 'motion-sweep.metadata.txt').write_text('\n'.join((
        'schema=' + SCHEMA, 'label=' + label, 'script.sha256=' + sha, 'seed=1', 'location=bigmap', 'arg.oracle=True', 'arg.oracleMaxDistance=150',
        'arg.pointCap=4', 'arg.minClearPoints=1', 'arg.resolveFrames=3', 'script.unavailable=none', 'settled=True', 'finish.reason=' + reason,
        'mvid=' + label, 'errors=')) + '\n', encoding='utf-8')


def self_test():
    failures = []

    def check(name, condition):
        if not condition:
            failures.append(name)

    with tempfile.TemporaryDirectory() as temp:
        temp = pathlib.Path(temp)
        write_synthetic(temp / 'a', 'a', 'sha1', 1)
        write_synthetic(temp / 'b', 'b', 'sha1', 2)
        write_synthetic(temp / 'other', 'c', 'sha2', 1)
        write_synthetic(temp / 'nooracle', 'd', 'sha1', 1, oracle=0, reason='explicit stop requested')
        summary = summarize_run(read_run(temp / 'a'), 1)
        strafe, ads, total = summary['strafe-slow'], summary['ads-enter-1'], summary['ALL']
        check('warmup rows excluded', total['frames'] == 16)
        check('missed renderer frames', strafe['missedRendererFrames'] == 4 and ads['missedRendererFrames'] == 1)
        check('missed frame share', abs(strafe['missedFramesShare'] - 0.2) < 1e-9)
        check('episode kinds', strafe['episodes.revealed'] == 2 and strafe['episodes.resolved'] == 1)
        check('warmup episode excluded', total['episodes'] == 4)
        check('latency p50 (frames)', strafe['latencyFrames']['p50'] == 3 and strafe['latencyFrames']['max'] == 4)
        check('resolved is censored', strafe['latencyFrames']['count'] == 2)
        check('latency ms', abs(strafe['latencyMs']['p50'] - 30.0) < 1e-9)
        check('start kinds', strafe['episodes.hide-created'] == 1 and strafe['episodes.became-visible'] == 2)
        check('result age distribution', strafe['resultAge']['max'] == 3 and abs(strafe['resultAgeShare']['0'] - 0.3) < 1e-9)
        check('hide/reveal counts', total['hidesSet'] == 16 and total['revealsSet'] == 16 and total['hideTransitions'] == 16)
        check('optic share', abs(ads['opticLiveShare'] - 4 / 6) < 1e-9)
        strict = summarize_run(read_run(temp / 'a'), 3)
        check('min clear filter', strict['strafe-slow']['episodes'] == 2 and strict['strafe-slow']['episodesFilteredByClearPoints'] == 1)
        unavailable = summarize_run(read_run(temp / 'nooracle'), 1)['ALL']
        check('unavailable oracle stays unavailable', unavailable['oracleFrames'] == 0 and unavailable['missedRendererFrames'] is None and unavailable['missedFramesShare'] is None)
        text, rows, status = analyze([temp / 'a', temp / 'b'], 1, False)
        check('comparison succeeds', status == 0 and 'comparison B - A' in text)
        check('comparison delta', 'latency frames p50' in text and rows)
        _, _, mismatch = analyze([temp / 'a', temp / 'other'], 1, False)
        check('script mismatch refused', mismatch == 2)
        _, _, forced = analyze([temp / 'a', temp / 'other'], 1, True)
        check('allow-mismatch', forced == 0)
        out_path = temp / 'out.csv'
        write_csv_new(out_path, rows)
        try:
            write_csv_new(out_path, rows)
            check('existing output preserved', False)
        except FileExistsError:
            check('existing output preserved', True)
        flawed = temp / 'flawed'
        flawed.mkdir()
        try:
            read_run(flawed)
            check('missing files rejected', False)
        except SystemExit:
            check('missing files rejected', True)
    if failures:
        print('SELF_TEST_FAIL: ' + ', '.join(failures))
        return 1
    print('MOTION_SWEEP_ANALYSIS_SELF_TEST_PASS')
    return 0


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('runs', nargs='*', help='one run directory, or two to compare B against A')
    parser.add_argument('--summary', help='write the text summary to a new file')
    parser.add_argument('--csv', help='write long-form metrics to a new CSV file')
    parser.add_argument('--min-clear-points', type=int, default=1, help='drop episodes whose maxClearPoints is lower (stricter truth)')
    parser.add_argument('--allow-mismatch', action='store_true', help='compare despite script/oracle/map provenance differences (diagnosis only)')
    parser.add_argument('--self-test', action='store_true')
    args = parser.parse_args(argv)
    if args.self_test:
        return self_test()
    if len(args.runs) not in (1, 2):
        parser.error('give one or two run directories')
    if args.min_clear_points < 1:
        parser.error('--min-clear-points must be >= 1')
    for path in (args.summary, args.csv):
        if path and pathlib.Path(path).exists():
            parser.error('refusing to replace existing output ' + path)
    text, rows, status = analyze(args.runs, args.min_clear_points, args.allow_mismatch)
    sys.stdout.write(text)
    if args.summary:
        write_new(args.summary, text)
    if args.csv:
        write_csv_new(args.csv, rows)
    return status


if __name__ == '__main__':
    sys.exit(main())
