"""Analyze one runtime-metrics CSV, standalone or appended to Benchmark (stdlib only).

python tests/analysis/AnalyzeRuntimeMetrics.py captures/run.csv --warmup-seconds 5
JSON is written to stdout unless --output is supplied; existing outputs are never replaced.
No baseline matching or performance-improvement inference is performed.
"""
import argparse
import collections
import csv
import hashlib
import json
import math
import pathlib
import re
import statistics
import sys

REQUIRED = {
    'captureSeconds', 'engineEpoch', 'metricFrame', 'metricMode',
    'gc0Delta', 'gc1Delta', 'gc2Delta', 'profilerMainMs', 'profilerRenderMs',
    'profilerGcMs', 'profilerAllocatedBytes', 'threadAllocatedBytes',
    'rawPacketLaneChanges', 'callbackThreadId', 'captureMainThreadId', 'aggregationValid',
    'deltaPrepareMs', 'deltaConsumeMs', 'deltaCallbackMs', 'deltaOtherCameraMs',
}
INTEGER_FIELDS = {
    'engineEpoch', 'metricFrame', 'metricMode', 'gc0Delta', 'gc1Delta', 'gc2Delta',
    'profilerAllocatedBytes', 'threadAllocatedBytes', 'rawPacketLaneChanges',
    'callbackThreadId', 'captureMainThreadId', 'aggregationValid',
}
CORE = ('deltaPrepareMs', 'deltaConsumeMs', 'deltaCallbackMs', 'deltaOtherCameraMs')
OVERLAY = ('deltaOverlayObserveMs', 'deltaOverlayRefreshMs', 'deltaOverlayRepaintMs')
FULL_FRAME = ('frameMs', 'cpuMainMs', 'cpuRenderMs', 'gpuFrameMs', 'presentationMs')
BACKGROUND_AUDIT_ELIGIBILITY = tuple('deltaBackgroundAuditEligibility' + name for name in (
    'Retired', 'MissingRenderer', 'Proxy', 'Sky', 'Coverage', 'Inactive', 'Layer', 'Policy', 'Accepted',
))
BACKGROUND_AUDIT_COVERAGE = tuple('deltaBackgroundAuditCoverage' + name for name in (
    'Player', 'UnknownDriver', 'NativeGlass', 'Window', 'Loot', 'Movable',
))


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def number(value, context):
    if not value or value.strip() != value:
        raise ValueError(context + ': empty or padded numeric value')
    try:
        # Keep large count sums exact instead of rounding them through a double.
        result = int(value) if re.fullmatch(r'[+-]?\d+', value) else float(value)
    except ValueError as error:
        raise ValueError(context + ': invalid numeric value ' + repr(value)) from error
    if math.isinf(result):
        raise ValueError(context + ': infinite values are malformed, not unavailable')
    return result


def load(path):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        reader = csv.reader(stream, strict=True)
        header = next(reader, None)
        if not header or any(not h or h != h.strip() for h in header):
            raise ValueError('missing, empty or padded CSV header')
        canonical = [h.casefold() for h in header]
        if len(set(canonical)) != len(header):
            raise ValueError('ambiguous duplicate CSV headers (case-insensitive)')
        missing = REQUIRED - set(header)
        if missing:
            raise ValueError('missing runtime metrics headers: ' + ', '.join(sorted(missing)))
        rows = []
        for cells in reader:
            line = reader.line_num
            if len(cells) != len(header):
                raise ValueError('line %d: column count %d, expected %d' % (line, len(cells), len(header)))
            rows.append(dict(zip(header, cells)))
        if not rows:
            raise ValueError('CSV has no samples')
    numeric = []
    for field in header:
        required_numeric = field in REQUIRED or field in FULL_FRAME or field.startswith('delta')
        if not required_numeric:
            try:
                for row in rows:
                    number(row[field], field)
            except ValueError:
                continue  # Benchmark also contains explicit text columns such as mode/rejection.
        numeric.append(field)
        for line, row in enumerate(rows, 2):
            value = number(row[field], 'line %d %s' % (line, field))
            integer = field in INTEGER_FIELDS or (field.startswith('delta') and not field.endswith('Ms'))
            if integer and (not math.isfinite(value) or int(value) != value):
                raise ValueError('line %d %s: expected finite integer' % (line, field))
            if (field.startswith('delta') or field in ('gc0Delta', 'gc1Delta', 'gc2Delta')) and value < 0:
                raise ValueError('line %d %s: negative delta' % (line, field))
            if value < 0 and value != -1:
                raise ValueError('line %d %s: negative value other than unavailable -1' % (line, field))
            row[field] = value
    previous_time = 0.0
    previous_epoch = None
    previous_mode = None
    main_thread = None
    for line, row in enumerate(rows, 2):
        t, epoch, mode = (row[f] for f in ('captureSeconds', 'engineEpoch', 'metricMode'))
        if not math.isfinite(t) or t < 0 or (line > 2 and t <= previous_time):
            raise ValueError('line %d: captureSeconds must be finite, nonnegative and strictly increasing' % line)
        if epoch < 1 or (previous_epoch is not None and epoch < previous_epoch):
            raise ValueError('line %d: engineEpoch regressed or is invalid' % line)
        if epoch == previous_epoch and mode != previous_mode:
            raise ValueError('line %d: mode changed without an engineEpoch change' % line)
        if row['aggregationValid'] != 1 or row.get('deltaThreadMismatch', 0) != 0:
            raise ValueError('line %d: thread-invalid aggregate; no summary is safe' % line)
        thread, callback = row['captureMainThreadId'], row['callbackThreadId']
        if thread < 1 or callback not in (-1, thread) or (main_thread is not None and thread != main_thread):
            raise ValueError('line %d: callback/capture thread mismatch' % line)
        row['_start'] = previous_time
        row['_transition'] = previous_epoch is not None and epoch != previous_epoch
        previous_time, previous_epoch, previous_mode, main_thread = t, epoch, mode, thread
    return header, numeric, rows


def summary(values):
    all_values = list(values)
    valid = sorted(v for v in all_values if math.isfinite(v) and v != -1)
    def percentile(fraction):
        position = (len(valid) - 1) * fraction
        low = int(position)
        high = min(low + 1, len(valid) - 1)
        return valid[low] + (valid[high] - valid[low]) * (position - low)
    return dict(count=len(valid), unavailable=len(all_values) - len(valid),
                mean=statistics.mean(valid) if valid else None,
                p50=percentile(.5) if valid else None,
                p95=percentile(.95) if valid else None,
                p99=percentile(.99) if valid else None,
                max=valid[-1] if valid else None)


def total(rows, name):
    if not rows or name not in rows[0]:
        return None
    values = [r[name] for r in rows]
    return sum(values) if all(math.isfinite(v) and v != -1 for v in values) else None


def ratio(numerator, denominator):
    return numerator / denominator if numerator is not None and denominator is not None and denominator > 0 else None


def summed(rows, fields):
    values = [total(rows, f) for f in fields]
    return sum(values) if all(v is not None for v in values) else None


def group_report(rows, numeric, warmup, first_group):
    # A later epoch is first observed at its first sample. Its transition interval
    # may straddle two modes/engines; never assign that work to either one.
    origin = 0.0 if first_group else rows[0]['captureSeconds']
    boundary = origin + warmup
    selected = [r for r in rows if not r['_transition'] and r['_start'] >= boundary]
    duration = sum(r['captureSeconds'] - r['_start'] for r in selected)
    metrics = {f: summary(r[f] for r in selected) for f in numeric}
    delta = [f for f in numeric if f.startswith('delta') and not f.endswith('Ms')]
    counts = {f: dict(sum=total(selected, f), perSecond=ratio(total(selected, f), duration)) for f in delta}
    audit = {f: counts[f] for f in delta if f.startswith(('deltaAudit', 'deltaEligibility', 'deltaCoverage'))}
    scoped_fields = BACKGROUND_AUDIT_ELIGIBILITY + BACKGROUND_AUDIT_COVERAGE
    scoped_available = all(f in counts for f in scoped_fields)
    scoped = dict(available=scoped_available,
                  unavailableReason=None if scoped_available else 'Capture lacks complete BackgroundAudit reason counters; global reasons cannot reconstruct them.',
                  counters={f: counts[f] for f in scoped_fields if f in counts},
                  eligibilityCheckOccurrences=summed(selected, BACKGROUND_AUDIT_ELIGIBILITY) if scoped_available else None,
                  coverageRejectionCheckOccurrences=summed(selected, BACKGROUND_AUDIT_COVERAGE) if scoped_available else None,
                  reasonScope='Full eligibility CHECK occurrences inside the serial main-thread background audit batch only, including partial work on failure. Cold-deferred visits retain renderer-liveness/immediate-parent checks but do not evaluate these reasons. Outside pending-geometry/static checks are excluded. Not necessarily one check per renderer or an exhaustive AuditVisits partition; Coverage reasons overlap EligibilityCoverage.')
    scans = ['delta' + name for name in (
        'ScanCpuPolicy', 'ScanDiagnosticFallback', 'ScanTokenGapFallback',
        'ScanInitialFallback', 'ScanDenseFallback', 'ScanGpuSparse',
    ) if 'delta' + name in delta]
    scan_total = summed(selected, scans)
    scan_rates = {f: dict(count=total(selected, f), fractionOfScanDecisions=ratio(total(selected, f), scan_total)) for f in scans}
    ages = {}
    for name, numerator, denominator in (
        ('queueAdmissionAgeFrames', 'QueueAdmissionAgeFrames', 'QueueAdmissionAgeSamples'),
        ('queueApplicationAgeFrames', 'QueueApplicationAgeFrames', 'QueueApplicationAgeSamples'),
        ('proofAdmissionAgeFrames', 'ProofAdmissionAgeFrames', 'ProofAdmissionAgeSamples'),
        ('completionSourceAgeFrames', 'CompletionSourceAgeFrames', 'CompletionAgeSamples'),
        ('consumedSourceAgeFrames', 'ConsumedSourceAgeFrames', 'ConsumedAgeSamples'),
        ('consumedCompletionAgeFrames', 'ConsumedCompletionAgeFrames', 'ConsumedCompletionAgeSamples'),
    ):
        n, d = total(selected, 'delta' + numerator), total(selected, 'delta' + denominator)
        ages[name] = dict(frameSum=n, samples=d, meanFrames=ratio(n, d))
    visits = total(selected, 'deltaAuditVisits')
    fallback_names = ('deltaScanDiagnosticFallback', 'deltaScanTokenGapFallback', 'deltaScanInitialFallback', 'deltaScanDenseFallback')
    return dict(engineEpoch=rows[0]['engineEpoch'], mode=rows[0]['metricMode'],
                inputCount=len(rows), count=len(selected), durationSeconds=duration,
                epochObservedSeconds=origin, warmupEndsSeconds=boundary,
                excludedCount=len(rows) - len(selected),
                excludedTransitionCount=sum(r['_transition'] for r in rows),
                numericMetrics=metrics, deltaCountTotalsAndRates=counts,
                coreEnvelopeMs=summary(sum(r[f] for f in CORE) for r in selected),
                coreEnvelopeComponents=list(CORE),
                coreEnvelopeTotalMs=summed(selected, CORE),
                coreEnvelopeMsPerSecond=ratio(summed(selected, CORE), duration),
                overlayInclusiveMs={f: metrics[f] for f in OVERLAY if f in metrics},
                audit=dict(counters=audit,
                           coldFraction=ratio(total(selected, 'deltaAuditColdVisits'), visits),
                           activeProofFraction=ratio(total(selected, 'deltaAuditActiveProofVisits'), visits),
                           coldDeferred=dict(available='deltaAuditColdDeferred' in counts,
                                             count=total(selected, 'deltaAuditColdDeferred'),
                                             fractionOfColdVisits=ratio(total(selected, 'deltaAuditColdDeferred'), total(selected, 'deltaAuditColdVisits')),
                                             meaning='Deferred expensive cold unsupported-driver refreshes, not skipped renderer-liveness or immediate-parent checks. Missing in older captures; unavailable is not zero.'),
                           reasonScope='Audit early-return reasons also include pending-geometry refreshes; global Eligibility*/Coverage* reasons include outside checks. Not an exhaustive partition of fallback-only AuditVisits.',
                           backgroundScopedReasons=scoped),
                scanPaths=scan_rates,
                fallbackFraction=ratio(summed(selected, fallback_names), scan_total),
                scanDenominator='sum of deltaScan* decision counters; CPU policy and GPU sparse are not fallbacks',
                ageRatios=ages,
                fullFrameOrPresentation={f: metrics[f] for f in FULL_FRAME if f in metrics})


def provenance(path):
    candidates = [pathlib.Path(str(path) + '.provenance.txt')]
    # Benchmark appends the same metrics but owns an adjacent standalone session.
    if not path.name.endswith('.metrics.csv'):
        candidates.append(pathlib.Path(str(path) + '.metrics.csv.provenance.txt'))
    records = []
    for sidecar in candidates:
        if sidecar.is_file():
            text = sidecar.read_text(encoding='utf-8-sig')
            records.append(dict(path=str(sidecar.resolve()), sha256=digest(sidecar), text=text))
    declared = set()
    for record in records:
        declared.update(value.strip() for value in re.findall(r'\bclassification=([^;\r\n]+)', record['text']))
    if len(declared) > 1:
        raise ValueError('conflicting explicit caller classifications in provenance')
    return records, next(iter(declared), 'unclassified (caller supplied no explicit classification)')


def analyze(path, warmup):
    header, numeric, rows = load(path)
    records, classification = provenance(path)
    groups = collections.OrderedDict()
    for row in rows:
        groups.setdefault((row['engineEpoch'], row['metricMode']), []).append(row)
    return dict(schema='runtime-metrics-analysis-1',
                input=dict(path=str(path.resolve()), sha256=digest(path), count=len(rows), headers=header),
                provenance=records, callerClassification=classification,
                warmupSeconds=warmup, percentileMethod='linear interpolation at (n-1)*p',
                unavailable='NaN or -1 -> null/omitted from statistics, never a measured zero',
                groups=[group_report(group, numeric, warmup, i == 0) for i, group in enumerate(groups.values())],
                interpretation=[
                    'Single input only: no matched baseline, improvement, live-raid or FPS claim.',
                    'Intervals start at capture start (0), then preceding captureSeconds; warmup-crossing intervals are excluded in full.',
                    'Later epoch warmup begins at first observation; its ambiguous transition interval is always excluded.',
                    'Core envelope is inclusive Prepare+Consume+Callback+OtherCamera only. Nested spans are not additive.',
                    'Overlay observe/refresh/repaint are separate inclusive spans and may overlap the core or each other; do not add them to the envelope.',
                    'Legacy Benchmark last-call/cumulative columns are summarized as supplied, never summed into delta work.',
                    'Profiler samples are latest Unity samples, not callback delta timings or proof of presentation latency.',
                    'frameMs, if present, is supplied Unity unscaledDeltaTime; CPU/GPU frame and presentation values appear only when explicitly supplied. No full frame/GPU time is derived from local spans.',
                    'Rates use the sum of retained interval durations; age means use summed frame ages / matching sample counts; null means no denominator or unavailable.',
                ])


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('current_csv', type=pathlib.Path)
    parser.add_argument('--warmup-seconds', type=float, default=5.0)
    parser.add_argument('--output', type=pathlib.Path)
    args = parser.parse_args(argv)
    if not math.isfinite(args.warmup_seconds) or args.warmup_seconds < 0:
        parser.error('--warmup-seconds must be finite and nonnegative')
    try:
        report = analyze(args.current_csv, args.warmup_seconds)
        text = json.dumps(report, indent=2, allow_nan=False) + '\n'
        if args.output:
            args.output.parent.mkdir(parents=True, exist_ok=True)
            with args.output.open('x', encoding='utf-8', newline='\n') as stream:
                stream.write(text)
        else:
            sys.stdout.write(text)
    except (OSError, ValueError, csv.Error, OverflowError) as error:
        parser.exit(2, 'error: %s\n' % error)


if __name__ == '__main__':
    main()
