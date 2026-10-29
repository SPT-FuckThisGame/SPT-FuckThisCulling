"""Compare A/D census renderer state, NOT GPU draw submissions (stdlib only).

python tests/analysis/CompareCensus.py A_DIR D_DIR [--csv comparison.csv]
Renderer IDs are joined only with a matching explicit session_id; otherwise scene
and hierarchy path are used. Existing CSV outputs are never replaced.
"""
import argparse
import collections
import csv
import io
import math
import pathlib
import sys
import tempfile

RENDERER_FIELDS = {
    'renderer_id', 'scene', 'path', 'mode', 'shader_bucket', 'drawn_colour_state',
    'estimated_query_colour_draws', 'unregistered_or_ineligible_reason',
    'handoff_seed', 'lod_state', 'lod_group_enabled', 'static_batched',
    'material_instancing', 'reason',
}
SHADER_FIELDS = {
    'mode', 'shader_bucket', 'category', 'lod_state', 'static_batched',
    'material_instancing', 'renderers', 'drawn_colour', 'estimated_query_colour_draws',
}
CSV_FIELDS = ('section', 'dimension', 'key', 'a_drawn_colour', 'd_drawn_colour',
              'delta_drawn_colour', 'a_estimated_query_colour_draws',
              'd_estimated_query_colour_draws', 'delta_estimated_query_colour_draws', 'count')


def load_csv(path, required):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        reader = csv.reader(stream, strict=True)
        header = next(reader, None)
        if not header or any(not field or field != field.strip() for field in header):
            raise ValueError(str(path) + ': missing, empty or padded CSV header')
        if len(set(field.casefold() for field in header)) != len(header):
            raise ValueError(str(path) + ': ambiguous duplicate CSV headers')
        missing = required - set(header)
        if missing:
            raise ValueError(str(path) + ': missing headers: ' + ', '.join(sorted(missing)))
        rows = []
        for cells in reader:
            if len(cells) != len(header):
                raise ValueError('%s line %d: column count %d, expected %d' %
                                 (path, reader.line_num, len(cells), len(header)))
            rows.append(dict(zip(header, cells)))
    return rows


def metadata(path):
    result = {}
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        if '=' not in line:
            continue
        key, value = line.split('=', 1)
        if key in result:
            raise ValueError(str(path) + ': duplicate metadata key ' + key)
        result[key] = value
    for field in ('mode', 'config_sha256', 'camera_position', 'camera_rotation'):
        if not result.get(field):
            raise ValueError(str(path) + ': missing ' + field)
    return result


def integer(value, context, allowed=None):
    try:
        if not value or value.strip() != value:
            raise ValueError()
        parsed = int(value)
    except ValueError as error:
        raise ValueError(context + ': expected integer, got ' + repr(value)) from error
    if allowed is not None and parsed not in allowed:
        raise ValueError(context + ': unexpected value ' + repr(value))
    return parsed


def vector(value, length, context):
    try:
        parts = [float(part) for part in value.split(',')]
        if len(parts) != length or not all(math.isfinite(part) for part in parts):
            raise ValueError()
    except ValueError as error:
        raise ValueError(context + ': expected %d finite comma-separated components' % length) from error
    return parts


def load(directory, mode):
    meta = metadata(directory / 'summary.txt')
    if meta['mode'] != mode:
        raise ValueError('%s: expected mode %s, found %s' % (directory, mode, meta['mode']))
    rows = load_csv(directory / 'renderers.csv', RENDERER_FIELDS)
    ids = set()
    totals = collections.defaultdict(lambda: [0, 0, 0])
    for line, row in enumerate(rows, 2):
        context = '%s renderers.csv line %d' % (directory, line)
        if row['mode'] != mode:
            raise ValueError(context + ': inconsistent mode')
        renderer_id = integer(row['renderer_id'], context + ' renderer_id')
        if renderer_id in ids:
            raise ValueError(context + ': duplicate renderer_id ' + row['renderer_id'])
        ids.add(renderer_id)
        row['renderer_id'] = renderer_id
        for field in ('drawn_colour_state', 'static_batched', 'material_instancing'):
            row[field] = integer(row[field], context + ' ' + field, (0, 1))
        row['lod_group_enabled'] = integer(row['lod_group_enabled'], context + ' lod_group_enabled', (-1, 0, 1))
        row['reason'] = integer(row['reason'], context + ' reason')
        row['estimated_query_colour_draws'] = integer(row['estimated_query_colour_draws'], context + ' estimated_query_colour_draws')
        if row['reason'] < -1 or row['estimated_query_colour_draws'] < 0:
            raise ValueError(context + ': invalid negative count/reason')
        total = totals[row['shader_bucket']]
        total[0] += 1
        total[1] += row['drawn_colour_state']
        total[2] += row['estimated_query_colour_draws']
    shaders = collections.defaultdict(lambda: [0, 0, 0])
    for line, row in enumerate(load_csv(directory / 'shader_summary.csv', SHADER_FIELDS), 2):
        context = '%s shader_summary.csv line %d' % (directory, line)
        if row['mode'] != mode:
            raise ValueError(context + ': inconsistent mode')
        for index, field in enumerate(('renderers', 'drawn_colour', 'estimated_query_colour_draws')):
            count = integer(row[field], context + ' ' + field)
            if count < 0:
                raise ValueError(context + ': negative count')
            shaders[row['shader_bucket']][index] += count
    if dict(totals) != dict(shaders):
        raise ValueError(str(directory) + ': shader_summary.csv totals disagree with renderers.csv')
    return dict(directory=directory, meta=meta, rows=rows, shaders=shaders)


def match_rows(a, d):
    same_session = bool(a['meta'].get('session_id')) and a['meta'].get('session_id') == d['meta'].get('session_id')
    remaining_a = {row['renderer_id']: row for row in a['rows']}
    remaining_d = {row['renderer_id']: row for row in d['rows']}
    pairs = []
    id_matches = 0
    if same_session:
        for renderer_id in sorted(remaining_a.keys() & remaining_d.keys()):
            ar, dr = remaining_a[renderer_id], remaining_d[renderer_id]
            # Instance IDs can be recycled after destruction even within a process.
            if (ar['scene'], ar['path']) == (dr['scene'], dr['path']):
                pairs.append((remaining_a.pop(renderer_id), remaining_d.pop(renderer_id)))
                id_matches += 1
    def by_path(rows):
        lookup = collections.defaultdict(list)
        for row in rows.values():
            lookup[(row['scene'], row['path'])].append(row)
        return lookup
    a_paths, d_paths = by_path(remaining_a), by_path(remaining_d)
    path_matches = 0
    for key in sorted(a_paths.keys() & d_paths.keys()):
        if len(a_paths[key]) != 1 or len(d_paths[key]) != 1:
            raise ValueError('ambiguous scene+path fallback %r; cannot safely identify renderer components' % (key,))
        ar, dr = a_paths[key][0], d_paths[key][0]
        pairs.append((remaining_a.pop(ar['renderer_id']), remaining_d.pop(dr['renderer_id'])))
        path_matches += 1
    pairs.extend((row, None) for row in remaining_a.values())
    pairs.extend((None, row) for row in remaining_d.values())
    return pairs, dict(id_matches=id_matches, path_matches=path_matches,
                       a_unmatched=len(remaining_a), d_unmatched=len(remaining_d))


def compare(a_directory, d_directory, allow_pose_mismatch=False):
    a, d = load(a_directory, 'A'), load(d_directory, 'D')
    if a['meta']['config_sha256'] != d['meta']['config_sha256']:
        raise ValueError('config_sha256 mismatch; collect matching configurations')
    ap = vector(a['meta']['camera_position'], 3, 'A camera_position')
    dp = vector(d['meta']['camera_position'], 3, 'D camera_position')
    distance = math.sqrt(sum((x - y) ** 2 for x, y in zip(ap, dp)))
    aq = vector(a['meta']['camera_rotation'], 4, 'A camera_rotation')
    dq = vector(d['meta']['camera_rotation'], 4, 'D camera_rotation')
    an, dn = math.hypot(*aq), math.hypot(*dq)
    if an == 0 or dn == 0:
        raise ValueError('camera_rotation: zero-length quaternion')
    dot = abs(sum((x / an) * (y / dn) for x, y in zip(aq, dq)))
    angle = math.degrees(2 * math.acos(min(1.0, dot)))
    mismatch = distance > .05 + 1e-12 or angle > .5 + 1e-10
    if mismatch and not allow_pose_mismatch:
        raise ValueError('camera pose mismatch: %.6f m, %.6f deg (limits 0.05 m, 0.5 deg); use --allow-pose-mismatch to inspect unmatched poses' % (distance, angle))
    pairs, matches = match_rows(a, d)
    records = []
    for bucket in sorted(a['shaders'].keys() | d['shaders'].keys()):
        av, dv = a['shaders'].get(bucket, [0, 0, 0]), d['shaders'].get(bucket, [0, 0, 0])
        records.append(dict(section='shader', dimension='shader_bucket', key=bucket,
                            a_drawn_colour=av[1], d_drawn_colour=dv[1], delta_drawn_colour=dv[1] - av[1],
                            a_estimated_query_colour_draws=av[2], d_estimated_query_colour_draws=dv[2],
                            delta_estimated_query_colour_draws=dv[2] - av[2]))
    d_only = [(ar, dr) for ar, dr in pairs if dr and dr['drawn_colour_state'] and (not ar or not ar['drawn_colour_state'])]
    a_only = [(ar, dr) for ar, dr in pairs if ar and ar['drawn_colour_state'] and (not dr or not dr['drawn_colour_state'])]
    dimensions = (
        ('unregistered_or_ineligible_reason', lambda ar, dr: dr['unregistered_or_ineligible_reason']),
        ('handoff_seed', lambda ar, dr: dr['handoff_seed']),
        ('lod_state/lod_group_enabled', lambda ar, dr: '%s/%s' % (dr['lod_state'], dr['lod_group_enabled'])),
        ('static_batched', lambda ar, dr: str(dr['static_batched'])),
        ('material_instancing', lambda ar, dr: str(dr['material_instancing'])),
        ('reason', lambda ar, dr: str(dr['reason'])),
    )
    for dimension, key in dimensions:
        for value, count in sorted(collections.Counter(key(ar, dr) for ar, dr in d_only).items()):
            records.append(dict(section='D_drawn_not_A', dimension=dimension, key=value, count=count))
    for value, count in sorted(collections.Counter(str(dr['reason']) if dr else '<absent in D>' for ar, dr in a_only).items()):
        records.append(dict(section='A_drawn_not_D', dimension='D reason', key=value, count=count))
    return dict(a=a, d=d, distance=distance, angle=angle, pose_override=mismatch,
                matches=matches, d_only=len(d_only), a_only=len(a_only), records=records)


def cell(value):
    return str(value).replace('|', '\\|').replace('\n', '\\n').replace('\r', '\\r') or '(empty)'


def render(report):
    lines = ['Census A/D comparison: renderer-state evidence, NOT GPU draw counts.',
             'A: ' + str(report['a']['directory']), 'D: ' + str(report['d']['directory']),
             'config_sha256=' + report['a']['meta']['config_sha256'],
             'Pose difference: %.6f m; %.6f deg%s' % (report['distance'], report['angle'], ' [MISMATCH OVERRIDDEN]' if report['pose_override'] else ''),
             'Matching: ' + ', '.join('%s=%d' % item for item in report['matches'].items()),
             'Unmatched renderers are absent, not proven hidden; they are included in the directional counts below.',
             'drawn_colour is active/enabled/colour-compatible state, not isVisible or a GPU draw.',
             'Estimated query colour draws are material-slot estimates; batching, instancing and camera/pass policy prevent draw-count equivalence.',
             'All deltas are D-A. Breakdown dimensions overlap; do not sum across dimensions.', '']
    for key in ('camera_fov', 'camera_pixels', 'query_interval', 'slice_index', 'slice_count', 'optic_merged', 'pc_static_cells', 'instanced_groups'):
        lines.append('%s: A=%s; D=%s' % (key, report['a']['meta'].get(key, 'unavailable'), report['d']['meta'].get(key, 'unavailable')))
    lines += ['', '| shader_bucket | A drawn_colour | D drawn_colour | D-A | A estimated_query_colour_draws | D estimated_query_colour_draws | D-A |',
              '| --- | ---: | ---: | ---: | ---: | ---: | ---: |']
    for row in report['records']:
        if row['section'] == 'shader':
            lines.append('| %s | %d | %d | %d | %d | %d | %d |' %
                         (cell(row['key']), row['a_drawn_colour'], row['d_drawn_colour'], row['delta_drawn_colour'],
                          row['a_estimated_query_colour_draws'], row['d_estimated_query_colour_draws'], row['delta_estimated_query_colour_draws']))
    for section, count in (('D_drawn_not_A', report['d_only']), ('A_drawn_not_D', report['a_only'])):
        lines += ['', '%s: %d (reason codes use D state; -1 = unavailable)' % (section, count),
                  '| dimension | value | renderers |', '| --- | --- | ---: |']
        rows = [row for row in report['records'] if row['section'] == section]
        lines.extend('| %s | %s | %d |' % (cell(row['dimension']), cell(row['key']), row['count']) for row in rows)
        if not rows:
            lines.append('| none | none | 0 |')
    return '\n'.join(lines) + '\n'


def write_csv(path, records):
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('x', encoding='utf-8', newline='') as stream:
        writer = csv.DictWriter(stream, fieldnames=CSV_FIELDS)
        writer.writeheader()
        writer.writerows(records)


def self_test():
    def write_export(directory, mode, rows, session='synthetic-session'):
        directory.mkdir()
        (directory / 'summary.txt').write_text('mode=%s\nconfig_sha256=%s\ncamera_position=0,0,0\ncamera_rotation=0,0,0,1\nsession_id=%s\n' %
                                             (mode, 'a' * 64, session), encoding='utf-8')
        header = sorted(RENDERER_FIELDS)
        with (directory / 'renderers.csv').open('w', encoding='utf-8-sig', newline='') as stream:
            writer = csv.DictWriter(stream, fieldnames=header)
            writer.writeheader()
            writer.writerows(rows)
        groups = collections.defaultdict(lambda: [0, 0, 0])
        for row in rows:
            counts = groups[(row['shader_bucket'], row['lod_state'], row['static_batched'], row['material_instancing'])]
            counts[0] += 1
            counts[1] += row['drawn_colour_state']
            counts[2] += row['estimated_query_colour_draws']
        with (directory / 'shader_summary.csv').open('w', encoding='utf-8', newline='') as stream:
            writer = csv.DictWriter(stream, fieldnames=sorted(SHADER_FIELDS))
            writer.writeheader()
            for (bucket, lod, static, instancing), counts in groups.items():
                writer.writerow(dict(mode=mode, shader_bucket=bucket, category='synthetic', lod_state=lod,
                                     static_batched=static, material_instancing=instancing, renderers=counts[0],
                                     drawn_colour=counts[1], estimated_query_colour_draws=counts[2]))
    def row(renderer_id, mode, drawn, reason, path=None):
        return dict(renderer_id=renderer_id, scene='synthetic', path=path or ('root/' + str(renderer_id)), mode=mode,
                    shader_bucket='Shader,Example', drawn_colour_state=drawn, estimated_query_colour_draws=2 * drawn,
                    unregistered_or_ineligible_reason='eligible', handoff_seed='claimed' if mode == 'D' else 'none',
                    lod_state='lod-active', lod_group_enabled=1, static_batched=0, material_instancing=1, reason=reason)
    def expect_failure(action, message):
        try:
            action()
        except ValueError as error:
            assert message in str(error), str(error)
        else:
            raise AssertionError('expected failure: ' + message)
    with tempfile.TemporaryDirectory(prefix='compare-census-') as temporary:
        root = pathlib.Path(temporary)
        a_dir, d_dir = root / 'A', root / 'D'
        write_export(a_dir, 'A', [row(1, 'A', 0, -1), row(2, 'A', 1, -1), row(3, 'A', 1, -1)])
        write_export(d_dir, 'D', [row(1, 'D', 1, 3), row(2, 'D', 0, 2), row(30, 'D', 1, 3, 'root/3')])
        report = compare(a_dir, d_dir)
        assert report['d_only'] == 1 and report['a_only'] == 1
        assert report['matches'] == dict(id_matches=2, path_matches=1, a_unmatched=0, d_unmatched=0)
        text = render(report)
        assert 'Shader,Example' in text and '| D reason | 2 | 1 |' in text
        assert next(r for r in report['records'] if r['section'] == 'shader')['a_estimated_query_colour_draws'] == 4
        write_csv(root / 'out.csv', report['records'])
        assert len(load_csv(root / 'out.csv', set(CSV_FIELDS))) == len(report['records'])
        summary = d_dir / 'summary.txt'
        original = summary.read_text(encoding='utf-8')
        summary.write_text(original.replace('camera_position=0,0,0', 'camera_position=0.051,0,0'), encoding='utf-8')
        expect_failure(lambda: compare(a_dir, d_dir), 'pose mismatch')
        assert compare(a_dir, d_dir, True)['pose_override']
        summary.write_text(original.replace('camera_rotation=0,0,0,1', 'camera_rotation=0,0,0.0052359638,0.9999862922'), encoding='utf-8')
        expect_failure(lambda: compare(a_dir, d_dir), 'pose mismatch')
        summary.write_text(original.replace('camera_rotation=0,0,0,1', 'camera_rotation=0,0,0,-1').replace('session_id=synthetic-session', 'session_id=other-session'), encoding='utf-8')
        fallback = compare(a_dir, d_dir)
        assert fallback['matches']['id_matches'] == 0 and fallback['matches']['path_matches'] == 3
        summary.write_text(original.replace('a' * 64, 'b' * 64), encoding='utf-8')
        expect_failure(lambda: compare(a_dir, d_dir, True), 'config_sha256 mismatch')
    return 'CompareCensus self-test PASS (synthetic inputs only)\n'


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('directories', type=pathlib.Path, nargs='*', metavar='DIR')
    parser.add_argument('--allow-pose-mismatch', action='store_true', help='override only the pose guard, never the configuration guard')
    parser.add_argument('--csv', type=pathlib.Path, help='write comparison records to a new CSV')
    parser.add_argument('--self-test', action='store_true', help='exercise synthetic exports in a temporary directory')
    args = parser.parse_args(argv)
    if args.self_test:
        if args.directories or args.csv or args.allow_pose_mismatch:
            parser.error('--self-test cannot be combined with inputs or output options')
    elif len(args.directories) != 2:
        parser.error('supply A_DIR D_DIR, or --self-test')
    try:
        if args.self_test:
            sys.stdout.write(self_test())
        else:
            report = compare(*args.directories, args.allow_pose_mismatch)
            text = render(report)
            if args.csv:
                write_csv(args.csv, report['records'])
            sys.stdout.write(text)
    except (OSError, ValueError, csv.Error, OverflowError, AssertionError) as error:
        parser.exit(2, 'error: %s\n' % error)


if __name__ == '__main__':
    main()
