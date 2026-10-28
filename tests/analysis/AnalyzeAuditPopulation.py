"""Analyze capture-local fallback-audit subjects (Python standard library only).

Usage: python tests/analysis/AnalyzeAuditPopulation.py runtime.csv --output audit.json
Also accepts runtime.csv.metrics.csv or its .audit-population.csv sidecar.
Existing output files are never overwritten. Exit 2 means invalid/incomplete input;
JSON still reports hashes and errors, never a plausible replacement census.
"""
import argparse
import collections
import csv
import hashlib
import json
import math
import pathlib
import re
import sys


POPULATION_FIELDS = "engineEpoch,entryIndex,incarnation,rendererId,uniqueSubjectId,cohort,rendererPath,scene,bodyDriverPath,animatorDriverPath,animationDriverPath,initialReason,initialDriverFlags,currentReason,currentDriverFlags,initialCold,initialQueryValid,currentQueryValid,visits,coldVisits,deferredVisits,fullChecks,firstVisitFrame,lastVisitFrame,firstVisitSeconds,lastVisitSeconds,policyRecoveryEvents,queryRecoveryEvents,everPolicyEligible,everQueryValid,everSuppressedAfterRecovery,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents,invalidations,parentChanges,ownerChanges,geometryChanges,reasonChanges,removed,retired,auditMemberAtEnd,exitStatus,observationStartSeconds,observationEndSeconds,neverObservedChange,auditTicks,studyStatus,studyError".split(',')
POPULATION_FIELDS += "initialQueryInvalidReason,currentQueryInvalidReason,initialActive,currentActive,initialEnabled,currentEnabled,initialForceRenderingOff,currentForceRenderingOff,initialShadowGroups,currentShadowGroups,currentRendererPath,currentScene,currentBodyDriverPath,currentAnimatorDriverPath,currentAnimationDriverPath".split(',')
POPULATION_FIELDS += "driverChanges,queryChanges,hideEvents,restoreEvents".split(',')
POPULATION_FIELDS.append('auditRemovalSeconds')
POPULATION_FIELDS.append('boundaryStateChanges')
SUMMARY_FIELDS = "engineEpoch,initialReason,initialDriverFlags,baselineUnique,addedUnique,visitedUnique,unvisitedUnique,fullCheckedUnique,coldPolicyIneligibleUnique,coldQueryInvalidUnique,everPolicyEligibleUnique,everQueryValidUnique,everSuppressedAfterRecoveryUnique,neverObservedChangeUnique,retiredUnique,removedUnique,visits,coldVisits,deferredVisits,fullChecks,policyRecoveryEvents,queryRecoveryEvents,boundaryPolicyRecoveryEvents,boundaryQueryRecoveryEvents,observationStartSeconds,observationEndSeconds,boundaryMs,auditTicks,studyStatus,studyError,exitStatus".split(',')
REASONS = set("Eligible Retired MissingRenderer Proxy Sky Player UnknownDriver NativeGlass Window Loot Movable Inactive Layer Policy".split())
BOOLEAN_FIELDS = set("initialCold everPolicyEligible everQueryValid everSuppressedAfterRecovery removed retired auditMemberAtEnd neverObservedChange".split())
BOOLEAN_FIELDS.add('boundaryStateChanges')
NATIVE_FLAGS = set("initialActive currentActive initialEnabled currentEnabled initialForceRenderingOff currentForceRenderingOff".split())
CHANGE_FIELDS = "policyRecoveryEvents queryRecoveryEvents boundaryPolicyRecoveryEvents boundaryQueryRecoveryEvents invalidations parentChanges ownerChanges geometryChanges reasonChanges".split()
CHANGE_FIELDS += "driverChanges queryChanges hideEvents restoreEvents".split()
CHANGE_FIELDS.append('boundaryStateChanges')
MATERIAL_FIELDS = "parentChanges ownerChanges geometryChanges invalidations reasonChanges driverChanges queryChanges hideEvents restoreEvents".split()
TEXT_FIELDS = set("cohort rendererPath scene bodyDriverPath animatorDriverPath animationDriverPath initialReason currentReason exitStatus studyStatus studyError".split())
TEXT_FIELDS.update("initialQueryInvalidReason currentQueryInvalidReason currentRendererPath currentScene currentBodyDriverPath currentAnimatorDriverPath currentAnimationDriverPath".split())
QUERY_REASONS = set("valid retired missing-renderer native-disabled forced-off no-mesh cached-invalid".split())
SUMMARY_COUNTS = SUMMARY_FIELDS[3:24]
LANE_FIELDS = 'initialAuditLane currentAuditLane fastVisits coldRecoveryVisits'.split()
LANES = ('None', 'Fast', 'ColdRecovery')
SCHEDULER_COUNTERS = 'FastAuditVisits ColdRecoveryVisits ColdRecoverySweepsStarted ColdRecoverySweepsCompleted ColdRecoveryPauseFrames ColdRecoveryOverrunFrames ColdRecoveryPromotions'.split()
POLICY_FIELDS = ('enabled', 'sweepSeconds', 'pauseSeconds', 'perFrameCap', 'sharedAuditBudgetMs')


def load_csv(path, required, optional_groups=()):
    with path.open(encoding='utf-8-sig', newline='') as stream:
        reader = csv.reader(stream, strict=True)
        header = next(reader, None)
        if not header or any(not f or f.strip() != f for f in header):
            raise ValueError(str(path) + ': missing, empty or padded header')
        if len(set(f.casefold() for f in header)) != len(header):
            raise ValueError(str(path) + ': duplicate CSV headers')
        missing = set(required) - set(header)
        if missing:
            raise ValueError(str(path) + ': missing headers: ' + ', '.join(sorted(missing)))
        for group in optional_groups:
            present = set(group) & set(header)
            if present and present != set(group):
                raise ValueError(str(path) + ': incomplete optional fields: ' + ', '.join(sorted(set(group) - present)))
        rows = []
        for cells in reader:
            if len(cells) != len(header):
                raise ValueError('%s line %d: incorrect column count' % (path, reader.line_num))
            rows.append(dict(zip(header, cells)))
    return rows


def integer(value, field, minimum=0):
    if not re.fullmatch(r'-?\d+', value):
        raise ValueError(field + ': expected integer, got ' + repr(value))
    n = int(value)
    if n < minimum:
        raise ValueError(field + ': value below ' + str(minimum))
    return n


def finite(value, field, minimum=0):
    if not value or value.strip() != value:
        raise ValueError(field + ': empty or padded numeric value')
    n = float(value)
    if not math.isfinite(n) or n < minimum:
        raise ValueError(field + ': expected finite value >= ' + str(minimum))
    return n


def parse_subjects(rows):
    ids, identities = set(), set()
    for row in rows:
        for f in POPULATION_FIELDS:
            if f in TEXT_FIELDS:
                continue
            if f.endswith('Seconds'):
                row[f] = finite(row[f], f, -1 if f in ('firstVisitSeconds', 'lastVisitSeconds', 'auditRemovalSeconds') else 0)
            else:
                minimum = -2147483648 if f == 'rendererId' else (-1 if f in NATIVE_FLAGS or f in ('firstVisitFrame', 'lastVisitFrame', 'auditTicks', 'initialShadowGroups', 'currentShadowGroups') else 0)
                row[f] = integer(row[f], f, minimum)
        for f in BOOLEAN_FIELDS:
            if row[f] not in (0, 1):
                raise ValueError(f + ': expected 0 or 1')
        for f in NATIVE_FLAGS:
            if row[f] not in (-1, 0, 1):
                raise ValueError(f + ': expected -1, 0 or 1')
        if row['initialQueryInvalidReason'] not in QUERY_REASONS or row['currentQueryInvalidReason'] not in QUERY_REASONS:
            raise ValueError('unknown query validity reason')
        if row['cohort'] not in ('baseline', 'addition'):
            raise ValueError('unknown cohort: ' + row['cohort'])
        if row['initialReason'] not in REASONS or row['currentReason'] not in REASONS:
            raise ValueError('unknown exclusive policy reason')
        if not 0 <= row['initialDriverFlags'] <= 7 or not 0 <= row['currentDriverFlags'] <= 7:
            raise ValueError('driver flags outside Rigidbody/Animator/Animation mask')
        if row['engineEpoch'] < 1 or row['uniqueSubjectId'] < 1:
            raise ValueError('invalid engine epoch or unique subject identity')
        identity = (row['engineEpoch'], row['entryIndex'], row['incarnation'])
        if identity in identities or row['uniqueSubjectId'] in ids:
            raise ValueError('duplicate subject/entry incarnation; refusing to count duplicate rows as unique')
        identities.add(identity)
        ids.add(row['uniqueSubjectId'])
        if row['coldVisits'] > row['visits'] or row['deferredVisits'] > row['visits']:
            raise ValueError('cold/deferred visits exceed total visits')
        if all(f in row for f in LANE_FIELDS):
            for f in LANE_FIELDS[:2]:
                if row[f] not in LANES:
                    raise ValueError(f + ': unknown audit lane')
            for f in LANE_FIELDS[2:]:
                row[f] = integer(row[f], f)
            if row['fastVisits'] + row['coldRecoveryVisits'] != row['visits']:
                raise ValueError('fastVisits + coldRecoveryVisits must equal visits')
            if bool(row['auditMemberAtEnd']) != (row['currentAuditLane'] != 'None'):
                raise ValueError('currentAuditLane contradicts final audit membership')
        start, end = row['observationStartSeconds'], row['observationEndSeconds']
        if end < start:
            raise ValueError('subject observation window regressed')
        removal = row['auditRemovalSeconds']
        if removal >= 0 and (not row['removed'] or not start <= removal <= end):
            raise ValueError('audit removal timestamp contradicts membership/exposure')
        if row['visits']:
            if not start <= row['firstVisitSeconds'] <= row['lastVisitSeconds'] <= end:
                raise ValueError('visit times outside subject exposure')
            if not 0 <= row['firstVisitFrame'] <= row['lastVisitFrame']:
                raise ValueError('invalid visit frame range')
        elif any(row[f] != -1 for f in ('firstVisitSeconds', 'lastVisitSeconds', 'firstVisitFrame', 'lastVisitFrame')):
            raise ValueError('unvisited subject has visit exposure')
        if row['everPolicyEligible'] and not (cold_policy(row) and row['policyRecoveryEvents']):
            raise ValueError('policy recovery flag outside initial cold ineligible cohort')
        if row['everQueryValid'] and not (row['initialCold'] and row['initialQueryValid'] != 1 and row['queryRecoveryEvents']):
            raise ValueError('query recovery flag outside initial cold query-invalid cohort')
        if row['everSuppressedAfterRecovery'] and not (row['everPolicyEligible'] or row['everQueryValid']):
            raise ValueError('suppression without observed recovery')
        completed_window = row['exitStatus'] == 'capture-stop'
        expected_unchanged = completed_window and row['visits'] > 0 and row['fullChecks'] > 0 and not row['removed'] and not row['retired'] and not any(row[f] for f in CHANGE_FIELDS)
        if bool(row['neverObservedChange']) != expected_unchanged:
            raise ValueError('neverObservedChange contradicts observed checks/changes')
        if row['studyStatus'] not in ('complete', 'incomplete'):
            raise ValueError('unknown study status')
        if (row['studyStatus'] == 'complete') != (not row['studyError']):
            raise ValueError('study status/error contradiction')
    return rows


def cold_policy(row):
    return row['initialCold'] == 1 and row['initialReason'] != 'Eligible'


def summary_counts(rows):
    return {
        'baselineUnique': sum(r['cohort'] == 'baseline' for r in rows),
        'addedUnique': sum(r['cohort'] == 'addition' for r in rows),
        'visitedUnique': sum(r['visits'] > 0 for r in rows),
        'unvisitedUnique': sum(r['visits'] == 0 for r in rows),
        'fullCheckedUnique': sum(r['fullChecks'] > 0 for r in rows),
        'coldPolicyIneligibleUnique': sum(cold_policy(r) for r in rows),
        'coldQueryInvalidUnique': sum(r['initialCold'] and r['initialQueryValid'] != 1 for r in rows),
        'everPolicyEligibleUnique': sum(r['everPolicyEligible'] for r in rows),
        'everQueryValidUnique': sum(r['everQueryValid'] for r in rows),
        'everSuppressedAfterRecoveryUnique': sum(r['everSuppressedAfterRecovery'] for r in rows),
        'neverObservedChangeUnique': sum(r['neverObservedChange'] for r in rows),
        'retiredUnique': sum(r['retired'] for r in rows),
        'removedUnique': sum(r['removed'] for r in rows),
        **{f: sum(r[f] for r in rows) for f in ('visits', 'coldVisits', 'deferredVisits', 'fullChecks', 'policyRecoveryEvents', 'queryRecoveryEvents', 'boundaryPolicyRecoveryEvents', 'boundaryQueryRecoveryEvents')},
    }


def validate_summary(rows, subjects):
    groups = collections.defaultdict(list)
    for r in subjects:
        groups[(r['engineEpoch'], r['initialReason'], r['initialDriverFlags'])].append(r)
    seen, metadata = set(), {}
    parsed = []
    for row in rows:
        row['engineEpoch'] = integer(row['engineEpoch'], 'engineEpoch')
        row['initialDriverFlags'] = integer(row['initialDriverFlags'], 'initialDriverFlags')
        for f in SUMMARY_COUNTS:
            row[f] = integer(row[f], f)
        for f in ('observationStartSeconds', 'observationEndSeconds', 'boundaryMs'):
            row[f] = finite(row[f], f)
        row['auditTicks'] = integer(row['auditTicks'], 'auditTicks', -1)
        epoch = row['engineEpoch']
        if epoch == 0 and (row['initialReason'] != '__capture__' or row['exitStatus'] != 'no-engine' or subjects):
            raise ValueError('epoch zero is reserved for no-engine capture metadata')
        key = (epoch, row['initialReason'], row['initialDriverFlags'])
        if key in seen:
            raise ValueError('duplicate summary group')
        seen.add(key)
        if row['observationEndSeconds'] < row['observationStartSeconds']:
            raise ValueError('summary observation window regressed')
        if row['studyStatus'] not in ('complete', 'incomplete') or (row['studyStatus'] == 'complete') != (not row['studyError']):
            raise ValueError('invalid summary status/error')
        if row['initialReason'] == '__capture__':
            if row['initialDriverFlags'] or any(row[f] for f in SUMMARY_COUNTS):
                raise ValueError('capture metadata row must not masquerade as a population group')
            metadata[epoch] = row
        else:
            if key not in groups:
                raise ValueError('summary group absent from population')
            expected = summary_counts(groups[key])
            for f, value in expected.items():
                if row[f] != value:
                    raise ValueError('summary/population mismatch: %s %s' % (key, f))
        parsed.append(row)
    if not metadata:
        raise ValueError('missing capture status/window metadata; empty file is not a zero population')
    if set(groups) != {k for k in seen if k[1] != '__capture__'}:
        raise ValueError('population group missing from summary')
    for row in parsed:
        meta = metadata.get(row['engineEpoch'])
        if meta is None:
            raise ValueError('summary engine missing capture metadata')
        for f in ('observationStartSeconds', 'observationEndSeconds', 'boundaryMs', 'studyStatus', 'studyError', 'exitStatus'):
            if row[f] != meta[f]:
                raise ValueError('inconsistent engine metadata: ' + f)
    for row in subjects:
        meta = metadata.get(row['engineEpoch'])
        if meta is None:
            raise ValueError('subject engine missing capture metadata')
        if row['observationStartSeconds'] < meta['observationStartSeconds'] or row['observationEndSeconds'] > meta['observationEndSeconds']:
            raise ValueError('subject exposure outside engine capture')
        if any(row[f] != meta[f] for f in ('studyStatus', 'studyError')):
            raise ValueError('subject/capture status mismatch')
    return metadata


def flags_name(flags):
    return '+'.join(name for bit, name in ((1, 'Rigidbody'), (2, 'Animator'), (4, 'Animation')) if flags & bit) or 'None'

def lane_effort(rows):
    available = bool(rows) and all(all(f in r for f in LANE_FIELDS) for r in rows)
    return {
        'status': 'available' if available else 'unavailable',
        'reason': None if available else 'optional lane fields absent or no subject rows; older captures do not measure lane effort',
        'initialLaneUnique': {lane: sum(r['initialAuditLane'] == lane for r in rows) for lane in LANES} if available else None,
        'currentLaneUnique': {lane: sum(r['currentAuditLane'] == lane for r in rows) for lane in LANES} if available else None,
        'fastVisits': sum(r['fastVisits'] for r in rows) if available else None,
        'coldRecoveryVisits': sum(r['coldRecoveryVisits'] for r in rows) if available else None,
        'visits': sum(r['visits'] for r in rows),
        'conserved': True if available else None,
        'scope': 'actual union-population audit visits; boundary lanes are not lane residence time; coldVisits retains no-active-proof meaning',
    }



def describe(rows):
    result = summary_counts(rows)
    baseline = [r for r in rows if r['cohort'] == 'baseline']
    denominator = [r for r in baseline if cold_policy(r)]
    no_recovery = [r for r in rows if not (r['policyRecoveryEvents'] or r['boundaryPolicyRecoveryEvents'])]
    denominator_no_recovery = [r for r in denominator if not (r['policyRecoveryEvents'] or r['boundaryPolicyRecoveryEvents'])]
    result.update({
        'uniqueSubjects': len(rows),
        'baselineColdPolicyIneligibleDenominator': len(denominator),
        'baselineColdPolicyIneligibleObservedPolicyRecoveryUnique': sum(r['everPolicyEligible'] for r in denominator),
        'baselineColdPolicyIneligibleBoundaryOnlyPolicyRecoveryUnique': sum(r['boundaryPolicyRecoveryEvents'] > 0 and not r['everPolicyEligible'] for r in denominator),
        'baselineColdPolicyIneligibleSubsequentlySuppressedUnique': sum(r['everSuppressedAfterRecovery'] and r['everPolicyEligible'] for r in denominator),
        'baselineColdPolicyIneligibleExposureSubjectSeconds': sum(r['observationEndSeconds'] - r['observationStartSeconds'] for r in denominator),
        'baselineColdPolicyIneligibleCensoredUnique': sum(r['removed'] or r['retired'] or r['exitStatus'] != 'capture-stop' for r in denominator),
        'baselineColdPolicyIneligibleUnvisitedUnique': sum(r['visits'] == 0 for r in denominator),
        'baselineColdPolicyIneligibleWithoutFullCheckUnique': sum(r['fullChecks'] == 0 for r in denominator),
        'baselineColdPolicyIneligibleVisits': sum(r['visits'] for r in denominator),
        'baselineColdPolicyIneligibleColdVisits': sum(r['coldVisits'] for r in denominator),
        'baselineColdPolicyIneligibleFullChecks': sum(r['fullChecks'] for r in denominator),
        'baselineColdPolicyIneligibleVisitsWithObservedRuntimePolicyRecovery': sum(r['visits'] for r in denominator if r['policyRecoveryEvents'] > 0),
        'baselineColdPolicyIneligibleVisitsWithBoundaryOnlyPolicyRecovery': sum(r['visits'] for r in denominator if r['boundaryPolicyRecoveryEvents'] > 0 and not r['policyRecoveryEvents']),
        'baselineColdPolicyIneligibleVisitsWithoutObservedRuntimePolicyRecovery': sum(r['visits'] for r in denominator if not r['policyRecoveryEvents']),
        'baselineColdPolicyIneligibleVisitsWithNoObservedPolicyRecovery': sum(r['visits'] for r in denominator_no_recovery),
        'baselineColdPolicyIneligibleColdVisitsWithNoObservedPolicyRecovery': sum(r['coldVisits'] for r in denominator_no_recovery),
        'baselineColdPolicyIneligibleFullChecksWithNoObservedPolicyRecovery': sum(r['fullChecks'] for r in denominator_no_recovery),
        'baselineColdPolicyIneligibleRepeatedVisitsWithNoObservedPolicyRecoveryBeyondFirst': sum(max(0, r['visits'] - 1) for r in denominator_no_recovery),
        'baselineColdPolicyEligibleQueryInvalidUnique': sum(r['initialCold'] and r['initialReason'] == 'Eligible' and r['initialQueryValid'] != 1 for r in baseline),
        'observedPolicyRecoveryAnyCohortUnique': sum(r['policyRecoveryEvents'] > 0 for r in rows),
        'observedQueryRecoveryAnyCohortUnique': sum(r['queryRecoveryEvents'] > 0 for r in rows),
        'boundaryOnlyPolicyRecoveryAnyCohortUnique': sum(r['boundaryPolicyRecoveryEvents'] > 0 and not r['policyRecoveryEvents'] for r in rows),
        'boundaryOnlyQueryRecoveryAnyCohortUnique': sum(r['boundaryQueryRecoveryEvents'] > 0 and not r['queryRecoveryEvents'] for r in rows),
        'onlyDeferredUnique': sum(r['visits'] > 0 and r['deferredVisits'] == r['visits'] and r['fullChecks'] == 0 for r in rows),
        'noFullEligibilityObservationUnique': sum(r['fullChecks'] == 0 for r in rows),
        'repeatedVisitsBeyondFirst': sum(max(0, r['visits'] - 1) for r in rows),
        'fullChecksPerUniqueFullChecked': result['fullChecks'] / result['fullCheckedUnique'] if result['fullCheckedUnique'] else None,
        'visitsPerVisitedUnique': result['visits'] / result['visitedUnique'] if result['visitedUnique'] else None,
        'subjectsWithNoObservedPolicyRecoveryUnique': len(no_recovery),
        'visitsToSubjectsWithNoObservedPolicyRecovery': sum(r['visits'] for r in no_recovery),
        'coldVisitsToSubjectsWithNoObservedPolicyRecovery': sum(r['coldVisits'] for r in no_recovery),
        'fullChecksOnSubjectsWithNoObservedPolicyRecovery': sum(r['fullChecks'] for r in no_recovery),
        'auditTimeForSubjectsWithNoObservedPolicyRecoveryMs': None,
        'auditTimeAttributionStatus': 'unavailable: exporter does not measure per-subject audit time; visits are not a timer budget',
        'exitStatusUnique': dict(sorted(collections.Counter(r['exitStatus'] for r in rows).items())),
        'notAuditMembersAtEndUnique': sum(not r['auditMemberAtEnd'] for r in rows),
        'observedExposureSubjectSeconds': sum(r['observationEndSeconds'] - r['observationStartSeconds'] for r in rows),
        'auditMembershipExposureSubjectSeconds': sum((r['auditRemovalSeconds'] if r['auditRemovalSeconds'] >= 0 else r['observationEndSeconds']) - r['observationStartSeconds'] for r in rows),
        'postAuditRemovalObservationSubjectSeconds': sum(r['observationEndSeconds'] - r['auditRemovalSeconds'] for r in rows if r['auditRemovalSeconds'] >= 0),
        'removedWithoutKnownRemovalTimeUnique': sum(r['removed'] and r['auditRemovalSeconds'] < 0 for r in rows),
        'observedMaterialEvents': {f: sum(r[f] for r in rows) for f in MATERIAL_FIELDS},
        'observedMaterialEventUnique': {f: sum(r[f] > 0 for r in rows) for f in MATERIAL_FIELDS},
        'noPolicyRecoveryButOtherMaterialObservationUnique': sum(not (r['policyRecoveryEvents'] or r['boundaryPolicyRecoveryEvents']) and (r['retired'] or r['removed'] or any(r[f] for f in MATERIAL_FIELDS)) for r in rows),
        'baselineColdPolicyIneligibleObservedQueryRecoveryUnique': sum(r['everQueryValid'] for r in denominator),
        'baselineColdPolicyIneligibleRecoveryFraction': sum(r['everPolicyEligible'] for r in denominator) / len(denominator) if denominator else None,
        'baselineColdPolicyIneligibleQueryRecoveryFraction': sum(r['everQueryValid'] for r in denominator) / len(denominator) if denominator else None,
        'baselineColdPolicyIneligibleSuppressionFraction': sum(r['everSuppressedAfterRecovery'] for r in denominator) / len(denominator) if denominator else None,
        'baselineNativeFlags': {f: {'trueUnique': sum(r[f] == 1 for r in baseline), 'falseUnique': sum(r[f] == 0 for r in baseline), 'unavailableUnique': sum(r[f] == -1 for r in baseline)} for f in ('initialActive', 'initialEnabled', 'initialForceRenderingOff')},
        'baselineInactiveFractionOfKnownActiveFlags': sum(r['initialActive'] == 0 for r in baseline) / sum(r['initialActive'] != -1 for r in baseline) if any(r['initialActive'] != -1 for r in baseline) else None,
        'initialQueryInvalidReasonUnique': dict(sorted(collections.Counter(r['initialQueryInvalidReason'] for r in rows).items())),
        'boundaryShadowAssociationDifferenceUnique': sum(r['initialShadowGroups'] >= 0 and r['currentShadowGroups'] >= 0 and r['initialShadowGroups'] != r['currentShadowGroups'] for r in rows),
        'boundaryNativeOrIdentityDifferenceUnique': sum(r['boundaryStateChanges'] > 0 for r in rows),
        'engineEndedCensoredUnique': sum('engine-cutover' in r['exitStatus'] or 'engine-disposed' in r['exitStatus'] for r in rows),
        'censoredUnique': sum(r['removed'] or r['retired'] or r['exitStatus'] != 'capture-stop' for r in rows),
    })
    result['auditLanes'] = lane_effort(rows)
    return result


def audit_cost(metrics):
    path = pathlib.Path(str(metrics) + '.totals.csv')
    if not path.is_file():
        return {'status': 'unavailable', 'auditMs': None, 'reason': 'totals sidecar absent'}
    rows = load_csv(path, ('counter', 'unit', 'cumulative', 'sampledCumulative', 'unsampledFinalDelta'))
    counters = {}
    for r in rows:
        name = r['counter']
        if name in counters:
            raise ValueError('duplicate totals counter: ' + name)
        counters[name] = r
    if 'ThreadMismatch' in counters and finite(counters['ThreadMismatch']['cumulative'], 'ThreadMismatch') != 0:
        return {'status': 'unavailable', 'auditMs': None, 'reason': 'thread-invalid aggregate timings'}
    if 'AuditMs' not in counters:
        return {'status': 'unavailable', 'auditMs': None, 'reason': 'AuditMs counter absent'}
    row = counters['AuditMs']
    if row['unit'] != 'ms':
        raise ValueError('AuditMs totals unit is not ms')
    return {'status': 'available', 'auditMs': finite(row['cumulative'], 'AuditMs'),
            'scope': 'inclusive audit envelope over entire capture, including unsampled tail and observer work; not reason- or subject-attributed'}
def scheduler_report(metrics):
    provenance = pathlib.Path(str(metrics) + '.provenance.txt')
    sections, boundary = {}, None
    if provenance.is_file():
        for line in provenance.read_text(encoding='utf-8-sig').splitlines():
            key, separator, value = line.partition('=')
            if not separator:
                continue
            if key == 'boundary':
                boundary = value
                sections.setdefault(boundary, {})
            elif key.startswith('coldRecovery.') and boundary is not None:
                if key in sections[boundary]:
                    raise ValueError('duplicate scheduler provenance within ' + boundary + ': ' + key)
                sections[boundary][key] = value

    def policy(values):
        known, missing = {}, []
        for field in POLICY_FIELDS:
            text = values.get('coldRecovery.' + field)
            if text is None or text == 'unavailable':
                missing.append(field)
                continue
            if field == 'enabled':
                if text.lower() not in ('true', 'false'):
                    raise ValueError('invalid cold recovery enabled policy')
                known[field] = text.lower() == 'true'
            elif field == 'perFrameCap':
                known[field] = integer(text, field, 1)
            else:
                known[field] = finite(text, field)
                if field == 'sweepSeconds' and known[field] <= 0:
                    raise ValueError('sweepSeconds must be positive')
        return {'status': 'available' if not missing else ('partial' if known else 'unavailable'),
                'known': known, 'missing': missing,
                'source': values.get('coldRecovery.policySource', 'unavailable'),
                'sharedAuditBudgetSource': values.get('coldRecovery.sharedAuditBudgetSource', 'unavailable')}

    stop = sections.get('stop', {})
    duration_text = stop.get('coldRecovery.captureSeconds')
    duration = None if duration_text is None or duration_text == 'unavailable' else finite(duration_text, 'captureSeconds')
    totals = pathlib.Path(str(metrics) + '.totals.csv')
    known = {}
    if totals.is_file():
        for row in load_csv(totals, ('counter', 'unit', 'cumulative', 'sampledCumulative', 'unsampledFinalDelta')):
            name = row['counter']
            if name not in SCHEDULER_COUNTERS + ['AuditVisits']:
                continue
            if name in known:
                raise ValueError('duplicate scheduler totals counter: ' + name)
            if row['unit'] != 'count':
                raise ValueError('scheduler counter unit is not count: ' + name)
            known[name] = integer(row['cumulative'], name)
    if all(f in known for f in ('FastAuditVisits', 'ColdRecoveryVisits', 'AuditVisits')):
        if known['FastAuditVisits'] + known['ColdRecoveryVisits'] != known['AuditVisits']:
            raise ValueError('FastAuditVisits + ColdRecoveryVisits must equal AuditVisits')
    missing = [f for f in SCHEDULER_COUNTERS if f not in known]
    return {
        'policy': policy(stop),
        'policyByBoundary': {name: policy(values) for name, values in sections.items()},
        'effort': {'status': 'available' if not missing else ('partial' if any(f in known for f in SCHEDULER_COUNTERS) else 'unavailable'),
                   'known': known, 'missing': missing,
                   'perCaptureSecond': {f: (known[f] / duration if f in known and duration and duration > 0 else None) for f in SCHEDULER_COUNTERS},
                   'rateDenominatorSeconds': duration,
                   'rateClock': stop.get('coldRecovery.captureClock', 'unavailable'),
                   'captureContext': stop.get('coldRecovery.captureContext', 'unavailable'),
                   'rateStatus': 'available' if duration and duration > 0 else 'unavailable',
                   'scope': 'whole-capture totals including unsampled tail; not per-subject timing or inferred latency'},
    }




def resolve_paths(path):
    s = str(path)
    if s.endswith('.audit-population.csv'):
        metrics = pathlib.Path(s[:-len('.audit-population.csv')])
    elif s.endswith('.audit-summary.csv'):
        metrics = pathlib.Path(s[:-len('.audit-summary.csv')])
    elif s.endswith('.metrics.csv'):
        metrics = path
    else:
        metrics = pathlib.Path(s + '.metrics.csv')
    return metrics, pathlib.Path(str(metrics) + '.audit-population.csv'), pathlib.Path(str(metrics) + '.audit-summary.csv')


def export_status(metrics):
    path = pathlib.Path(str(metrics) + '.provenance.txt')
    if not path.is_file():
        return {'status': 'unavailable', 'error': 'provenance absent'}
    keys = ('auditPopulation.exportStatus', 'auditPopulation.exportError')
    sections = {}
    boundary = None
    for line in path.read_text(encoding='utf-8-sig').splitlines():
        key, separator, value = line.partition('=')
        if not separator:
            continue
        if key == 'boundary':
            if value not in ('start', 'stop') or value in sections:
                raise ValueError('unknown or duplicate provenance boundary: ' + value)
            if value == 'start' and 'stop' in sections:
                raise ValueError('provenance boundary order regressed')
            boundary = value
            sections[boundary] = {}
        elif key in keys:
            if boundary is None:
                raise ValueError('audit export provenance outside a boundary: ' + key)
            if key in sections[boundary]:
                raise ValueError('duplicate audit export provenance within ' + boundary + ': ' + key)
            sections[boundary][key] = value
    for name, values in sections.items():
        if set(values) != set(keys):
            raise ValueError('missing audit export provenance pair within ' + name)
        status, error = (values[key] for key in keys)
        if status not in ('ok', 'incomplete') or (status == 'ok') != (not error):
            raise ValueError('contradictory audit export provenance within ' + name)
    if 'stop' not in sections:
        return {'status': 'incomplete', 'error': 'missing completed stop provenance boundary'}
    if 'start' not in sections:
        raise ValueError('stop provenance boundary has no start boundary')
    stop = sections['stop']
    return {'status': stop[keys[0]], 'error': stop[keys[1]], 'boundary': 'stop',
            'boundaries': {name: {'status': values[keys[0]], 'error': values[keys[1]]}
                           for name, values in sections.items()}}


def analyze(path, top=0):
    metrics, population, summary = resolve_paths(path)
    result = {'status': 'invalid', 'inputs': [], 'errors': []}
    candidates = list(dict.fromkeys((path, population, summary, metrics, pathlib.Path(str(metrics) + '.totals.csv'), pathlib.Path(str(metrics) + '.provenance.txt'))))
    for p in candidates:
        if p.is_file():
            data = p.read_bytes()
            result['inputs'].append({'path': str(p.resolve()), 'sha256': hashlib.sha256(data).hexdigest(), 'bytes': len(data), 'status': 'present'})
        else:
            result['inputs'].append({'path': str(p.resolve()), 'status': 'unavailable', 'sha256': None})
    try:
        result['exportStatus'] = export_status(metrics)
        if result['exportStatus']['status'] == 'incomplete':
            result.update(status='incomplete', population=None, observedWindow=None,
                          errors=[result['exportStatus']['error']],
                          interpretation='Sidecar export failed: no valid census or recovery denominator is asserted.')
            return result
        subjects = parse_subjects(load_csv(population, POPULATION_FIELDS, optional_groups=(LANE_FIELDS,)))
        metadata = validate_summary(load_csv(summary, SUMMARY_FIELDS), subjects)
        result['captureAuditCost'] = audit_cost(metrics)
        result['coldRecoveryScheduler'] = scheduler_report(metrics)
        incomplete = [m for m in metadata.values() if m['studyStatus'] != 'complete']
        result['status'] = 'incomplete' if incomplete else 'complete'
        result['errors'] = [m['studyError'] for m in incomplete]
        result['observedWindow'] = {'startSeconds': min(m['observationStartSeconds'] for m in metadata.values()), 'endSeconds': max(m['observationEndSeconds'] for m in metadata.values()), 'engines': [
            {f: m[f] for f in ('engineEpoch', 'observationStartSeconds', 'observationEndSeconds', 'boundaryMs', 'studyStatus', 'studyError', 'exitStatus')} for _, m in sorted(metadata.items())]}
        if incomplete:
            result['population'] = None
            result['interpretation'] = 'Study incomplete: no valid census or recovery denominator is asserted.'
            return result
        if set(metadata) == {0}:
            result['status'] = 'unavailable'
            result['population'] = None
            result['interpretation'] = 'No active visibility engine was observed; this is not a measured zero audit population.'
            return result
        groups = collections.defaultdict(list)
        for row in subjects:
            groups[(row['initialReason'], row['initialDriverFlags'])].append(row)
        result['population'] = describe(subjects)
        result['cohorts'] = {c: describe([r for r in subjects if r['cohort'] == c]) for c in ('baseline', 'addition')}
        result['byInitialReasonAndDriverCombination'] = [
            {'initialReason': reason, 'initialDriverFlags': flags, 'driverCombination': flags_name(flags), **describe(rows)} for (reason, flags), rows in sorted(groups.items())]
        result['baselineByExclusiveReasonUnique'] = {reason: sum(r['cohort'] == 'baseline' and r['initialReason'] == reason for r in subjects) for reason in sorted(REASONS)}
        reason_groups = collections.defaultdict(list)
        for row in subjects:
            reason_groups[row['initialReason']].append(row)
        result['byInitialReason'] = [{'initialReason': reason, **describe(rows)} for reason, rows in sorted(reason_groups.items())]
        result['interpretation'] = [
            'Capture-local unique engine/entry incarnations, not renderer lifetime counts or visit counts.',
            'Full checks can occur outside audit visits; deferred/unvisited exposure is not unchanged eligibility.',
            'No observed change is not proof of physical immutability. Removed, retired and engine-ended subjects are censored.',
            'Always-ineligible physics subjects may move without bounds observations; absence of tracked eligibility/lifecycle/identity change is not physical stasis.',
            'No eligibility recovery does not mean useless audit work: parent/owner/shadow changes, invalidations and retirement/reuse can matter independently.',
            'Boundary-only recovery is separate from normal runtime observations and is not attributed to an audit.',
            'Recovery denominator is baseline cold policy-ineligible subjects; policy-eligible query-invalid subjects and additions are separate.',
            'Capture-on measurements include observer and boundary work; no saving relative to capture-off is inferred.',
        ]
        if top:
            result['topRepeatedSubjects'] = [{f: r[f] for f in ('engineEpoch', 'entryIndex', 'incarnation', 'rendererId', 'uniqueSubjectId', 'cohort', 'rendererPath', 'scene', 'initialReason', 'initialDriverFlags', 'visits', 'fullChecks', 'policyRecoveryEvents', 'boundaryPolicyRecoveryEvents', 'exitStatus')} for r in sorted(subjects, key=lambda r: (-r['visits'], r['uniqueSubjectId']))[:top]]
    except (OSError, ValueError, csv.Error) as error:
        result['status'] = 'invalid'
        result['errors'].append(str(error))
        result['population'] = None
    return result


def main(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('input', type=pathlib.Path)
    parser.add_argument('--output', type=pathlib.Path, help='new JSON file; defaults to stdout')
    parser.add_argument('--top-repeat-names', type=int, default=0, metavar='N')
    args = parser.parse_args(argv)
    if args.top_repeat_names < 0:
        parser.error('--top-repeat-names must be nonnegative')
    result = analyze(args.input, args.top_repeat_names)
    text = json.dumps(result, indent=2, allow_nan=False) + '\n'
    if args.output:
        try:
            with args.output.open('x', encoding='utf-8', newline='\n') as stream:
                stream.write(text)
        except OSError as error:
            print(str(error), file=sys.stderr)
            return 2
    else:
        sys.stdout.write(text)
    return 0 if result['status'] == 'complete' else 2


if __name__ == '__main__':
    sys.exit(main())
