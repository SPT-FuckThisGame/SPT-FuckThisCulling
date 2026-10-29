"""Compare matched A/D benchmark captures using only the Python standard library.

Usage: python tests/analysis/CompareBenchmark.py CSV [CSV ...] [--csv OUT]
       python tests/analysis/CompareBenchmark.py --self-test

Read <CSV>.benchmark-meta.txt, or adjacent benchmark-meta.txt for older captures.
Existing output files are never replaced. No game or third-party modules are needed.
"""
import argparse
import bisect
import collections
import contextlib
import csv
import io
import math
import pathlib
import random
import re
import statistics
import tempfile


CYCLE_METRICS = (
    'mainThreadKcycles', 'renderThreadKcycles', 'jobWorkerKcycles', 'processKcycles',
)
CYCLE_MS_METRICS = tuple(metric.replace('Kcycles', 'ApproxBusyMs') for metric in CYCLE_METRICS)

METRICS = (
    'frameMs', 'cpuMainMs', 'cpuRenderMs', 'gpuFrameMs', 'drawCalls', 'batches',
    'setPassCalls', 'triangles', 'cameraRenderMs', 'waitForPresentMs',
) + CYCLE_METRICS
STATS = ('count', 'missing', 'p50', 'p95', 'p99', 'mean')
DELTA_STATS = ('p50', 'p95', 'p99', 'mean')
SEED = 2119
BOOTSTRAP_REPETITIONS = 2000
OUTPUT_FIELDS = ('type', 'run', 'arm', 'pair', 'metric', 'stat', 'value')


def number(text, context):
    # Match AnalyzeRuntimeMetrics: keep integer counters exact; NaN and -1 are
    # unavailable, but infinity is malformed rather than an unavailable sample.
    if not text or text.strip() != text:
        raise ValueError(context + ': empty or padded numeric value')
    try:
        value = int(text) if re.fullmatch(r'[+-]?\d+', text) else float(text)
    except ValueError as error:
        raise ValueError(context + ': invalid numeric value ' + repr(text)) from error
    if math.isinf(value):
        raise ValueError(context + ': infinite values are malformed, not unavailable')
    if value < 0 and value != -1:
        raise ValueError(context + ': negative value other than unavailable -1')
    return value


def available(value):
    return math.isfinite(value) and value != -1


def percentile(sorted_values, fraction):
    if not sorted_values:
        return None
    position = (len(sorted_values) - 1) * fraction
    low = int(position)
    high = min(low + 1, len(sorted_values) - 1)
    return sorted_values[low] + (sorted_values[high] - sorted_values[low]) * (position - low)


def summarize(values):
    values = list(values)
    valid = sorted(value for value in values if available(value))
    return dict(count=len(valid), missing=len(values) - len(valid),
                p50=percentile(valid, .5), p95=percentile(valid, .95),
                p99=percentile(valid, .99), mean=statistics.mean(valid) if valid else None)


def difference(d_value, a_value):
    return d_value - a_value if d_value is not None and a_value is not None else None


def read_metadata(path):
    metadata = {}
    for line, text in enumerate(path.read_text(encoding='utf-8-sig').splitlines(), 1):
        if not text.strip() or text.lstrip().startswith('#'):
            continue
        key, separator, value = text.partition('=')
        if not separator or not key or key != key.strip() or not value or value != value.strip():
            raise ValueError('%s:%d: expected unpadded key=value' % (path, line))
        if key in metadata:
            raise ValueError('%s:%d: duplicate metadata key %s' % (path, line, key))
        metadata[key] = value
    missing = {'config_sha256', 'assembly_mvid', 'arm_schedule'} - metadata.keys()
    if missing:
        raise ValueError('%s: missing required metadata: %s' % (path, ', '.join(sorted(missing))))
    if not re.fullmatch(r'[0-9a-fA-F]{64}', metadata['config_sha256']):
        raise ValueError('%s: config_sha256 must contain 64 hexadecimal digits' % path)
    if not re.fullmatch(r'[0-9a-fA-F]{8}(?:-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}', metadata['assembly_mvid']):
        raise ValueError('%s: assembly_mvid must be a hyphenated GUID' % path)
    schedule = metadata['arm_schedule'].split(',')
    if len(schedule) < 2 or len(schedule) % 2:
        raise ValueError('%s: arm_schedule must contain complete adjacent A/D pairs' % path)
    expected = []
    for index in range(1, len(schedule) // 2 + 1):
        modes = ('A', 'D') if index % 2 else ('D', 'A')
        expected.extend(mode + str(index) for mode in modes)
    if schedule != expected:
        raise ValueError('%s: malformed arm_schedule; expected %s' % (path, ','.join(expected)))
    if 'matched_repeats' in metadata:
        repeats = metadata['matched_repeats']
        if not re.fullmatch(r'[1-9]\d*', repeats) or len(schedule) != 4 * int(repeats):
            raise ValueError('%s: matched_repeats must match complete four-arm ABBA cycles' % path)
    for key in ('matched_arm_seconds', 'matched_warmup_seconds'):
        if key in metadata:
            value = number(metadata[key], '%s %s' % (path, key))
            if not math.isfinite(value) or value < 0 or (key == 'matched_arm_seconds' and value == 0):
                raise ValueError('%s: %s must be finite and %s' %
                                 (path, key, 'positive' if key == 'matched_arm_seconds' else 'nonnegative'))
    if 'tsc_mhz' in metadata:
        rate = number(metadata['tsc_mhz'], '%s tsc_mhz' % path)
        if not math.isfinite(rate):
            raise ValueError('%s: tsc_mhz must be finite or -1' % path)
    return metadata


def metadata_for(path):
    exact = pathlib.Path(str(path) + '.benchmark-meta.txt')
    fallback = path.parent / 'benchmark-meta.txt'
    if exact.is_file():
        # A directory may contain several captures. Its generic metadata may
        # belong to another capture, so never substitute it for an exact sidecar.
        return exact, read_metadata(exact)
    if fallback.is_file():
        return fallback, read_metadata(fallback)
    raise ValueError('%s: missing %s or adjacent benchmark-meta.txt' % (path, exact.name))


def load(path, run_id):
    metadata_path, metadata = metadata_for(path)
    schedule = metadata['arm_schedule'].split(',')
    rate = float(metadata.get('tsc_mhz', '-1'))
    arms = collections.OrderedDict((label, []) for label in schedule)
    ui_excluded = dict.fromkeys(schedule, 0)
    last_frame = None
    last_arm = -1
    retained_started = set()
    excluded_warmup = excluded_unlabelled = total_rows = 0
    with path.open(encoding='utf-8-sig', newline='') as stream:
        reader = csv.reader(stream, strict=True)
        header = next(reader, None)
        if not header or any(not field or field != field.strip() for field in header):
            raise ValueError('%s: missing, empty or padded CSV header' % path)
        if len({field.casefold() for field in header}) != len(header):
            raise ValueError('%s: ambiguous duplicate CSV headers (case-insensitive)' % path)
        metrics = METRICS + (('vertices',) if 'vertices' in header else ())
        missing = set(tuple(metric for metric in metrics if metric not in CYCLE_METRICS) +
                      ('frame', 'mode', 'armLabel', 'armWarmup')) - set(header)
        if missing:
            raise ValueError('%s: missing benchmark headers: %s' % (path, ', '.join(sorted(missing))))
        for cells in reader:
            context = '%s:%d' % (path, reader.line_num)
            if len(cells) != len(header):
                raise ValueError('%s: column count %d, expected %d' % (context, len(cells), len(header)))
            total_rows += 1
            row = dict(zip(header, cells))
            frame = number(row['frame'], context + ' frame')
            if not math.isfinite(frame) or frame < 0 or int(frame) != frame or (last_frame is not None and frame <= last_frame):
                raise ValueError(context + ': frame must be a finite nonnegative strictly increasing integer')
            last_frame = frame
            if row['armWarmup'] not in ('0', '1'):
                raise ValueError(context + ': armWarmup must be 0 or 1')
            if row.get('uiOpen', '0') not in ('0', '1'):
                raise ValueError(context + ': uiOpen must be 0 or 1')
            for metric in metrics:
                text = row.get(metric, '-1')
                row[metric] = number('-1' if metric in CYCLE_METRICS and text == '' else text,
                                     context + ' ' + metric)
            for cycles, milliseconds in zip(CYCLE_METRICS, CYCLE_MS_METRICS):
                row[milliseconds] = row[cycles] / rate if rate > 0 and available(row[cycles]) else -1
            label = row['armLabel']
            if not label:
                excluded_unlabelled += 1
                continue
            if label not in arms:
                raise ValueError(context + ': armLabel not present in arm_schedule: ' + repr(label))
            arm_index = schedule.index(label)
            if arm_index < last_arm:
                raise ValueError(context + ': arm order regressed relative to arm_schedule')
            last_arm = arm_index
            if row['mode'] != label[0]:
                raise ValueError(context + ': mode disagrees with armLabel')
            if row['armWarmup'] == '1':
                if label in retained_started:
                    raise ValueError(context + ': warmup appears after retained samples in ' + label)
                excluded_warmup += 1
                continue
            if row.get('uiOpen', '0') == '1':
                ui_excluded[label] += 1
                continue
            retained_started.add(label)
            arms[label].append(row)
    if not total_rows:
        raise ValueError('%s: CSV has no samples' % path)
    empty = [label for label, rows in arms.items() if not rows]
    if empty:
        raise ValueError('%s: no retained samples for scheduled arm(s): %s' % (path, ', '.join(empty)))
    return dict(id=run_id, path=path.resolve(), metadata_path=metadata_path.resolve(), metadata=metadata,
                arms=arms, metrics=metrics, total=total_rows, warmup=excluded_warmup,
                unlabelled=excluded_unlabelled, ui_open=sum(ui_excluded.values()),
                ui_excluded=ui_excluded)


def metric_values(rows, metric):
    # Optional historical columns and derived metrics are unavailable, not zero.
    return [row.get(metric, -1) for row in rows]


def paired_rows(run):
    labels = list(run['arms'])
    for index in range(0, len(labels), 2):
        first, second = labels[index:index + 2]
        a_label, d_label = (first, second) if first[0] == 'A' else (second, first)
        yield index // 2 + 1, a_label, d_label, run['arms'][a_label], run['arms'][d_label]


def weighted_median(axis, clusters, multiplicities, mode):
    """Find a pooled median without copying/sorting repeated bootstrap rows."""
    total = sum(len(cluster[mode]) * weight for cluster, weight in zip(clusters, multiplicities))
    def order_statistic(rank):
        low, high = 0, len(axis) - 1
        while low < high:
            middle = (low + high) // 2
            count = sum(bisect.bisect_right(cluster[mode], axis[middle]) * weight
                        for cluster, weight in zip(clusters, multiplicities) if weight)
            if count > rank:
                high = middle
            else:
                low = middle + 1
        return axis[low]
    low = order_statistic((total - 1) // 2)
    high = order_statistic(total // 2)
    return low + (high - low) * .5


def bootstrap(runs, metric):
    # Independent files are the largest available blocks. Within a single file
    # keep each neighboring A/D pair intact. Never bootstrap individual frames.
    unit = 'whole input run' if len(runs) > 1 else 'adjacent A/D arm pair'
    blocks = []
    if len(runs) > 1:
        for run in runs:
            blocks.append({mode: [row for label, rows in run['arms'].items() if label[0] == mode for row in rows]
                           for mode in ('A', 'D')})
    else:
        for _, _, _, a_rows, d_rows in paired_rows(runs[0]):
            blocks.append(dict(A=a_rows, D=d_rows))
    clusters = []
    for block in blocks:
        values = {mode: sorted(value for value in metric_values(rows, metric) if available(value))
                  for mode, rows in block.items()}
        if values['A'] and values['D']:
            clusters.append(values)
    result = dict(unit=unit, clusters=len(clusters), omitted=len(blocks) - len(clusters),
                  estimate=None, low=None, high=None)
    if not clusters:
        return result
    axes = {mode: sorted({value for cluster in clusters for value in cluster[mode]}) for mode in ('A', 'D')}
    def delta(weights):
        return (weighted_median(axes['D'], clusters, weights, 'D') -
                weighted_median(axes['A'], clusters, weights, 'A'))
    result['estimate'] = delta([1] * len(clusters))
    if len(clusters) < 2:
        return result
    rng = random.Random(SEED)
    samples = []
    for _ in range(BOOTSTRAP_REPETITIONS):
        weights = [0] * len(clusters)
        for _ in clusters:
            weights[rng.randrange(len(clusters))] += 1
        samples.append(delta(weights))
    samples.sort()
    result.update(low=percentile(samples, .05), high=percentile(samples, .95))
    return result


def analyze(paths):
    resolved = [path.resolve() for path in paths]
    if len(set(resolved)) != len(resolved):
        raise ValueError('duplicate input CSV paths would count the same capture twice')
    runs = [load(path, 'R%d' % index) for index, path in enumerate(paths, 1)]
    for key in ('config_sha256', 'assembly_mvid'):
        if len({run['metadata'][key].casefold() for run in runs}) != 1:
            raise ValueError('refusing to mix differing %s metadata' % key)
    metrics = METRICS + (('vertices',) if any('vertices' in run['metrics'] for run in runs) else ())
    if any(float(run['metadata'].get('tsc_mhz', '-1')) > 0 for run in runs):
        metrics += CYCLE_MS_METRICS
    records = []
    def emit(kind, run='', arm='', pair='', metric='', stat='', value=None):
        records.append(dict(type=kind, run=run, arm=arm, pair=pair, metric=metric, stat=stat, value=value))
    def emit_summary(kind, run, arm, metric, rows):
        summary = summarize(metric_values(rows, metric))
        for stat in STATS:
            emit(kind, run, arm, metric=metric, stat=stat, value=summary[stat])
        return summary
    for run in runs:
        emit('input', run['id'], stat='path', value=str(run['path']))
        emit('input', run['id'], stat='metadata_path', value=str(run['metadata_path']))
        for key, value in run['metadata'].items():
            emit('metadata', run['id'], stat=key, value=value)
        for key in ('total', 'warmup', 'unlabelled', 'ui_open'):
            emit('excluded' if key != 'total' else 'input', run['id'], stat=key, value=run[key])
        for label, rows in run['arms'].items():
            emit('excluded', run['id'], label, stat='ui_open', value=run['ui_excluded'][label])
            for metric in metrics:
                emit_summary('arm', run['id'], label, metric, rows)
        for pair, a_label, d_label, a_rows, d_rows in paired_rows(run):
            for metric in metrics:
                a_stats = summarize(metric_values(a_rows, metric))
                d_stats = summarize(metric_values(d_rows, metric))
                for stat in DELTA_STATS:
                    emit('pair_delta', run['id'], d_label + '-' + a_label, 'P%d' % pair,
                         metric, stat, difference(d_stats[stat], a_stats[stat]))
    for metric in metrics:
        pooled = {}
        for mode in ('A', 'D'):
            rows = [row for run in runs for label, arm_rows in run['arms'].items()
                    if label[0] == mode for row in arm_rows]
            pooled[mode] = emit_summary('pooled', 'ALL', mode, metric, rows)
        for stat in DELTA_STATS:
            emit('pooled_delta', 'ALL', 'D-A', metric=metric, stat=stat,
                 value=difference(pooled['D'][stat], pooled['A'][stat]))
        interval = bootstrap(runs, metric)
        for stat, value in interval.items():
            emit('bootstrap90', 'ALL', 'D-A', metric=metric, stat=stat, value=value)
    for stat, value in (('seed', SEED), ('repetitions', BOOTSTRAP_REPETITIONS)):
        emit('method', stat=stat, value=value)
    return runs, metrics, records


def display(value):
    if value is None:
        return 'unavailable'
    return format(value, '.9g') if isinstance(value, float) else str(value)


def render(runs, metrics, records):
    lines = [
        'Matched A/D benchmark comparison (D minus A; negative is lower, not proof of an improvement).',
        'Counts are available/missing rows; NaN and -1 are unavailable, never measured zero.',
        'Percentiles use linear interpolation at (n-1)*p. Pooled statistics weight retained rows equally.',
        'No plugin-local timing sums, derived FPS, presentation-latency or live-game performance claims.',
        'Bootstrap: deterministic seed %d, %d draws, percentile 90%% interval [p05,p95].' % (SEED, BOOTSTRAP_REPETITIONS),
        'Resample whole input runs when multiple files exist; otherwise resample adjacent A/D arm pairs.',
        'Each cluster keeps every retained frame in both modes, including repeated recorder values.',
        'Repeated batch/counter rows are not independent bootstrap observations and are not deduplicated.',
        'Blocks missing all available values in either mode are omitted for that metric only;',
        'bootstrap estimate uses those complete blocks and may differ from the all-row pooled delta.',
        'Fewer than two complete blocks: interval unavailable. Few blocks or correlated blocks limit inference.',
        'Separate files are assumed separate runs; duplicate paths are rejected, independent acquisition is not proven.',
        'Matching config/MVID is required, but does not establish equal workload/camera or causal performance gains.',
        '',
    ]
    for run in runs:
        lines.append('%s: %s' % (run['id'], run['path']))
        lines.append('  metadata: %s' % run['metadata_path'])
        for key, value in run['metadata'].items():
            lines.append('  %s=%s' % (key, value))
        lines.append('  rows=%d; excluded warmup=%d, unlabelled=%d, uiOpen=%d; retained=%d' %
                     (run['total'], run['warmup'], run['unlabelled'], run['ui_open'],
                      sum(map(len, run['arms'].values()))))
        for label, count in run['ui_excluded'].items():
            lines.append('  %s: excluded uiOpen=%d (after warm-up exclusion)' % (label, count))
    # Keep one line per metric rather than a wall of one-value records on stdout.
    grouped = collections.OrderedDict()
    for record in records:
        if record['type'] in ('arm', 'pair_delta', 'pooled', 'pooled_delta', 'bootstrap90'):
            key = tuple(record[name] for name in ('type', 'run', 'arm', 'pair', 'metric'))
            grouped.setdefault(key, {})[record['stat']] = record['value']
    previous = None
    for (kind, run, arm, pair, metric), values in grouped.items():
        section = (kind, run, arm, pair)
        if section != previous:
            lines.append('\n%s %s %s %s' % section)
            previous = section
        label = metric + ' (approx CPU-busy ms at nominal TSC)' if metric in CYCLE_MS_METRICS else metric
        lines.append('  %s: %s' % (label, ', '.join('%s=%s' % (key, display(value)) for key, value in values.items())))
    lines.append('\nInterpret lower timings/counters in workload context; availability and tail statistics matter.')
    return '\n'.join(lines) + '\n'


def self_test():
    """Synthetic correctness checks only; these are not performance measurements."""
    with tempfile.TemporaryDirectory(prefix='compare-benchmark-') as temporary:
        root = pathlib.Path(temporary)
        paths = []
        metadata_text = ('plugin_version=test-only\nassembly_mvid=01234567-89ab-cdef-0123-456789abcdef\n'
                         'config_sha256=' + 'a' * 64 + '\narm_schedule=A1,D1,D2,A2\n'
                         'matched_arm_seconds=2\nmatched_warmup_seconds=1\nmatched_repeats=1\ntsc_mhz=1000\n')
        for index, offset in enumerate((0, 2), 1):
            directory = root / str(index)
            directory.mkdir()
            path = directory / 'benchmark.csv'
            paths.append(path)
            # Exercise exact sidecar preference and generic fallback separately.
            sidecar = pathlib.Path(str(path) + '.benchmark-meta.txt') if index == 1 else directory / 'benchmark-meta.txt'
            sidecar.write_text(metadata_text, encoding='utf-8')
            with path.open('x', encoding='utf-8-sig', newline='') as stream:
                writer = csv.writer(stream)
                file_metrics = (METRICS[:-len(CYCLE_METRICS)] + ('vertices',) + CYCLE_METRICS if index == 1
                                else METRICS[:-len(CYCLE_METRICS)] + ('vertices',))
                writer.writerow(('frame', 'mode', 'armLabel', 'armWarmup') + file_metrics +
                                (('uiOpen',) if index == 1 else ()))
                frame = 0
                def write_row(label, warmup, value, missing=False, ui_open=0):
                    nonlocal frame
                    frame += 1
                    numbers = [value] * len(file_metrics)
                    numbers[file_metrics.index('cpuMainMs')] = -1
                    numbers[file_metrics.index('gpuFrameMs')] = 'NaN' if missing else value
                    if 'renderThreadKcycles' in file_metrics:
                        numbers[file_metrics.index('renderThreadKcycles')] = -1
                    extra = (ui_open,) if index == 1 else ()
                    numbers[file_metrics.index('vertices')] = value * 3
                    writer.writerow((frame, label[:1] or 'A', label, warmup) + tuple(numbers) + extra)
                write_row('', 0, 9999)
                for label in ('A1', 'D1', 'D2', 'A2'):
                    write_row(label, 1, 9999)
                    if index == 1:
                        write_row(label, 0, 9999, ui_open=1)
                    base = (10 if label[0] == 'A' else 7) + offset
                    write_row(label, 0, base, True)
                    write_row(label, 0, base + 2)
                    if index == 1:
                        write_row(label, 0, 9999, ui_open=1)
        def check(condition, message):
            if not condition:
                raise AssertionError(message)
        runs, _, records = analyze(paths)
        def value(kind, run, arm, metric, stat):
            return next(record['value'] for record in records if
                        (record['type'], record['run'], record['arm'], record['metric'], record['stat']) ==
                        (kind, run, arm, metric, stat))
        check(len(runs) == 2 and runs[0]['warmup'] == 4 and runs[0]['unlabelled'] == 1, 'exclusions')
        check(runs[0]['ui_open'] == 8 and runs[1]['ui_open'] == 0, 'UI and legacy exclusions')
        check(all(count == 2 for count in runs[0]['ui_excluded'].values()), 'per-arm UI exclusions')
        check(value('excluded', 'R1', 'A1', '', 'ui_open') == 2, 'machine UI exclusions')
        check(all(len(rows) == 2 for run in runs for rows in run['arms'].values()),
              'warmup and reopened-menu rows must not be retained')
        check(value('arm', 'R1', 'A1', 'frameMs', 'p50') == 11, 'warmup contamination')
        check(value('arm', 'R2', 'A1', 'frameMs', 'p50') == 13, 'run-local reused labels')
        check(value('arm', 'R1', 'A1', 'cpuMainMs', 'count') == 0, '-1 count')
        check(value('arm', 'R1', 'A1', 'cpuMainMs', 'missing') == 2, '-1 missing')
        check(value('arm', 'R1', 'A1', 'cpuMainMs', 'mean') is None, '-1 must not become zero')
        check(value('arm', 'R1', 'A1', 'gpuFrameMs', 'count') == 1, 'NaN omission')
        check(value('pair_delta', 'R1', 'D1-A1', 'frameMs', 'mean') == -3, 'A-first paired delta')
        check(value('pair_delta', 'R1', 'D2-A2', 'frameMs', 'p50') == -3, 'D-first paired delta')
        check(value('pooled_delta', 'ALL', 'D-A', 'frameMs', 'p50') == -3, 'pooled median delta')
        for stat in ('estimate', 'low', 'high'):
            check(value('bootstrap90', 'ALL', 'D-A', 'frameMs', stat) == -3, 'cluster interval ' + stat)
        check(value('bootstrap90', 'ALL', 'D-A', 'cpuMainMs', 'low') is None, 'missing interval')
        check(bootstrap(runs, 'frameMs') == bootstrap(runs, 'frameMs'), 'deterministic bootstrap')
        for metric in CYCLE_METRICS:
            check(value('arm', 'R2', 'A1', metric, 'mean') is None, 'legacy cycle column ' + metric)
            check(value('arm', 'R2', 'A1', metric, 'missing') == 2, 'legacy missing count ' + metric)
        check(value('arm', 'R1', 'A1', 'mainThreadKcycles', 'mean') == 11, 'cycle mean')
        check(value('arm', 'R1', 'A1', 'renderThreadKcycles', 'mean') is None, 'unavailable render cycles')
        check(value('arm', 'R1', 'A1', 'mainThreadApproxBusyMs', 'mean') == .011, 'nominal TSC conversion')
        check(value('pair_delta', 'R2', 'D1-A1', 'processKcycles', 'mean') is None, 'legacy pair unavailable')
        check(value('pooled_delta', 'ALL', 'D-A', 'mainThreadKcycles', 'p50') == -3, 'cycle pooled delta')
        check(value('bootstrap90', 'ALL', 'D-A', 'mainThreadKcycles', 'omitted') == 1, 'legacy bootstrap omitted')
        check(value('bootstrap90', 'ALL', 'D-A', 'renderThreadKcycles', 'estimate') is None, 'cycle bootstrap unavailable')
        one_run = bootstrap(runs[:1], 'frameMs')
        check(one_run['unit'] == 'adjacent A/D arm pair' and one_run['clusters'] == 2, 'single-run clustering')
        output = root / 'report.csv'
        stdout = io.StringIO()
        with contextlib.redirect_stdout(stdout):
            main([str(path) for path in paths] + ['--csv', str(output)])
        check('D-A' in stdout.getvalue() and 'Resample whole input runs' in stdout.getvalue(), 'plain-text report')
        check('approx CPU-busy ms at nominal TSC' in stdout.getvalue(), 'derived cycle label')
        with output.open(encoding='utf-8', newline='') as stream:
            exported = list(csv.DictReader(stream))
        check(any(row['type'] == 'bootstrap90' and row['stat'] == 'low' and row['value'] == '-3.0'
                  for row in exported), 'machine CSV interval')
        check(any(row['metric'] == 'cpuMainMs' and row['stat'] == 'mean' and row['value'] == ''
                  for row in exported), 'machine CSV unavailable must be blank')
        def rejected(arguments, expected):
            errors = io.StringIO()
            with contextlib.redirect_stderr(errors), contextlib.redirect_stdout(io.StringIO()):
                try:
                    main(arguments)
                except SystemExit as error:
                    check(error.code == 2 and expected in errors.getvalue(), 'rejection: ' + expected)
                else:
                    raise AssertionError('expected rejection: ' + expected)
        original = output.read_bytes()
        rejected([str(paths[0]), '--csv', str(output)], 'error:')
        check(output.read_bytes() == original, 'existing output was replaced')
        metadata_path = paths[1].parent / 'benchmark-meta.txt'
        for key, replacement in (('config_sha256', 'b' * 64),
                                 ('assembly_mvid', 'ffffffff-89ab-cdef-0123-456789abcdef')):
            changed = '\n'.join(key + '=' + replacement if line.startswith(key + '=') else line
                                for line in metadata_text.splitlines()) + '\n'
            metadata_path.write_text(changed, encoding='utf-8')
            rejected([str(path) for path in paths], 'differing ' + key)
        metadata_path.write_text(metadata_text.replace('arm_schedule=A1,D1,D2,A2', 'arm_schedule=A1,D2,D1,A2'), encoding='utf-8')
        rejected([str(paths[1])], 'malformed arm_schedule')
        metadata_path.write_text('\n'.join(line for line in metadata_text.splitlines()
                                           if not line.startswith('config_sha256=')), encoding='utf-8')
        rejected([str(paths[1])], 'missing required metadata')
        metadata_path.write_text(metadata_text, encoding='utf-8')
        rejected([str(paths[0]), str(paths[0])], 'duplicate input')
        with paths[1].open(encoding='utf-8-sig', newline='') as stream:
            table = list(csv.reader(stream))
        original_table = [row[:] for row in table]
        table[2][3] = '2'
        with paths[1].open('w', encoding='utf-8', newline='') as stream:
            csv.writer(stream).writerows(table)
        rejected([str(paths[1])], 'armWarmup must be 0 or 1')
        table = original_table
        for row in table[1:]:
            if row[2] == 'A2':
                row[3] = '1'
        with paths[1].open('w', encoding='utf-8', newline='') as stream:
            csv.writer(stream).writerows(table)
        rejected([str(paths[1])], 'no retained samples')
    print('CompareBenchmark self-test passed (synthetic correctness only; no performance evidence).')


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument('inputs', metavar='CSV', type=pathlib.Path, nargs='*')
    parser.add_argument('--csv', dest='output_csv', metavar='OUT', type=pathlib.Path,
                        help='also write long-form machine-readable CSV; never replace an existing file')
    parser.add_argument('--self-test', action='store_true', help='run synthetic temporary-file correctness checks')
    args = parser.parse_args(argv)
    if args.self_test:
        if args.inputs or args.output_csv:
            parser.error('--self-test cannot be combined with input CSVs or --csv')
        self_test()
        return
    if not args.inputs:
        parser.error('at least one input CSV is required (or use --self-test)')
    try:
        runs, metrics, records = analyze(args.inputs)
        text = render(runs, metrics, records)
        if args.output_csv:
            args.output_csv.parent.mkdir(parents=True, exist_ok=True)
            with args.output_csv.open('x', encoding='utf-8', newline='') as stream:
                writer = csv.DictWriter(stream, fieldnames=OUTPUT_FIELDS)
                writer.writeheader()
                writer.writerows(records)
        print(text, end='')
    except (OSError, ValueError, csv.Error, OverflowError) as error:
        parser.exit(2, 'error: %s\n' % error)


if __name__ == '__main__':
    main()
