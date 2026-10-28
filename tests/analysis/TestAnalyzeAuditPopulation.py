"""Consumer-visible audit analysis boundaries; no Unity/runtime scaffolding.

Run: python -m unittest discover -s tests/analysis -p TestAnalyzeAuditPopulation.py
"""
import collections
import csv
import pathlib
import tempfile
import unittest

import AnalyzeAuditPopulation as audit


def subject(identity=1, **changes):
    row = {f: '' if f in audit.TEXT_FIELDS else 0 for f in audit.POPULATION_FIELDS}
    row.update(engineEpoch=1, entryIndex=identity, incarnation=1, rendererId=-77,
               uniqueSubjectId=identity, cohort='baseline', initialReason='UnknownDriver',
               currentReason='UnknownDriver', initialDriverFlags=1, currentDriverFlags=1,
               initialCold=1, visits=100, coldVisits=100, fullChecks=25,
               firstVisitFrame=1, lastVisitFrame=100, firstVisitSeconds=1,
               lastVisitSeconds=9, observationEndSeconds=10, neverObservedChange=1,
               auditTicks=-1, auditRemovalSeconds=-1, studyStatus='complete', exitStatus='capture-stop', auditMemberAtEnd=1,
               initialQueryInvalidReason='cached-invalid', currentQueryInvalidReason='cached-invalid',
               initialActive=1, currentActive=1, initialEnabled=1, currentEnabled=1,
               rendererPath='scene/quoted,"renderer"\nchild', scene='ordinary scene')
    row.update(changes)
    return row


def export(directory, rows, exit_status='capture-stop'):
    metrics = pathlib.Path(directory) / 'capture.csv.metrics.csv'
    with pathlib.Path(str(metrics) + '.audit-population.csv').open('w', newline='', encoding='utf-8') as stream:
        fields = audit.POPULATION_FIELDS + [f for f in audit.LANE_FIELDS if any(f in row for row in rows)]
        writer = csv.DictWriter(stream, fieldnames=fields)
        writer.writeheader()
        writer.writerows(rows)
    groups = collections.defaultdict(list)
    for row in rows:
        groups[(row['engineEpoch'], row['initialReason'], row['initialDriverFlags'])].append(row)
    summaries = []
    for epoch in sorted({r['engineEpoch'] for r in rows} or {0}):
        summaries.append(dict.fromkeys(audit.SUMMARY_FIELDS, 0))
        summaries[-1].update(engineEpoch=epoch, initialReason='__capture__', observationEndSeconds=10,
                             auditTicks=-1, studyStatus='complete', studyError='',
                             exitStatus=exit_status if epoch else 'no-engine')
    # This fixture writer is independent of the analyzer's summary reducer.
    for (epoch, reason, flags), items in sorted(groups.items()):
        row = dict.fromkeys(audit.SUMMARY_FIELDS, 0)
        row.update(engineEpoch=epoch, initialReason=reason, initialDriverFlags=flags,
                   observationEndSeconds=10, auditTicks=-1, studyStatus='complete',
                   studyError='', exitStatus=exit_status)
        predicates = {
            'baselineUnique': lambda r: r['cohort'] == 'baseline',
            'addedUnique': lambda r: r['cohort'] == 'addition',
            'visitedUnique': lambda r: r['visits'] > 0,
            'unvisitedUnique': lambda r: r['visits'] == 0,
            'fullCheckedUnique': lambda r: r['fullChecks'] > 0,
            'coldPolicyIneligibleUnique': lambda r: r['initialCold'] == 1 and r['initialReason'] != 'Eligible',
            'coldQueryInvalidUnique': lambda r: r['initialCold'] == 1 and r['initialQueryValid'] != 1,
        }
        for field, predicate in predicates.items():
            row[field] = sum(predicate(r) for r in items)
        for field in ('everPolicyEligible', 'everQueryValid', 'everSuppressedAfterRecovery', 'neverObservedChange', 'retired', 'removed'):
            row[field + 'Unique'] = sum(r[field] for r in items)
        for field in ('visits', 'coldVisits', 'deferredVisits', 'fullChecks', 'policyRecoveryEvents', 'queryRecoveryEvents', 'boundaryPolicyRecoveryEvents', 'boundaryQueryRecoveryEvents'):
            row[field] = sum(r[field] for r in items)
        summaries.append(row)
    with pathlib.Path(str(metrics) + '.audit-summary.csv').open('w', newline='', encoding='utf-8') as stream:
        writer = csv.DictWriter(stream, fieldnames=audit.SUMMARY_FIELDS)
        writer.writeheader()
        writer.writerows(summaries)
    pathlib.Path(str(metrics) + '.provenance.txt').write_text(
        'schema=runtime-metrics-1\nboundary=start\n'
        'auditPopulation.exportStatus=ok\nauditPopulation.exportError=\n'
        'schema=runtime-metrics-1\nboundary=stop\n'
        'auditPopulation.exportStatus=ok\nauditPopulation.exportError=\n',
        encoding='utf-8')
    return metrics


class AuditAnalysisBoundaries(unittest.TestCase):
    def analyze(self, rows):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, rows)
            return audit.analyze(metrics, top=5)

    def test_old_23_captures_keep_union_census_and_lanes_unavailable_not_zero(self):
        result = self.analyze([subject(), subject(2, cohort='addition')])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['uniqueSubjects'], 2)
        self.assertEqual(result['population']['baselineColdPolicyIneligibleDenominator'], 1)
        lanes = result['population']['auditLanes']
        self.assertEqual(lanes['status'], 'unavailable')
        self.assertIsNone(lanes['fastVisits'])
        self.assertIsNone(lanes['coldRecoveryVisits'])
        self.assertIsNone(lanes['initialLaneUnique'])
        self.assertIsNone(lanes['conserved'])
        scheduler = result['coldRecoveryScheduler']
        self.assertEqual(scheduler['policy']['known'], {})
        self.assertEqual(scheduler['effort']['known'], {})
        self.assertIsNone(scheduler['effort']['perCaptureSecond']['ColdRecoveryVisits'])

    def test_lane_conservation_preserves_recovery_denominators_and_reused_identity(self):
        result = self.analyze([
            subject(entryIndex=0, initialAuditLane='ColdRecovery', currentAuditLane='Fast',
                    fastVisits=20, coldRecoveryVisits=80, currentReason='Eligible',
                    policyRecoveryEvents=1, everPolicyEligible=1, reasonChanges=1, neverObservedChange=0),
            subject(2, entryIndex=0, incarnation=2, cohort='addition',
                    initialAuditLane='Fast', currentAuditLane='ColdRecovery',
                    fastVisits=60, coldRecoveryVisits=40),
        ])
        self.assertEqual(result['status'], 'complete', result['errors'])
        population = result['population']
        self.assertEqual(population['uniqueSubjects'], 2)
        self.assertEqual(population['baselineColdPolicyIneligibleDenominator'], 1)
        self.assertEqual(population['baselineColdPolicyIneligibleObservedPolicyRecoveryUnique'], 1)
        lanes = population['auditLanes']
        self.assertEqual(lanes['initialLaneUnique'], {'None': 0, 'Fast': 1, 'ColdRecovery': 1})
        self.assertEqual(lanes['currentLaneUnique'], {'None': 0, 'Fast': 1, 'ColdRecovery': 1})
        self.assertEqual(lanes['fastVisits'], 80)
        self.assertEqual(lanes['coldRecoveryVisits'], 120)
        self.assertEqual(lanes['fastVisits'] + lanes['coldRecoveryVisits'], population['visits'])
        self.assertEqual(population['coldVisits'], 200)  # Legacy cold state is not a lane.
        self.assertTrue(lanes['conserved'])
        self.assertEqual(result['cohorts']['baseline']['auditLanes']['coldRecoveryVisits'], 80)
        self.assertEqual(result['byInitialReason'][0]['auditLanes']['fastVisits'], 80)

    def test_optional_lane_fields_reject_partial_unknown_and_nonconserving_rows(self):
        for changes in (
            {'fastVisits': 100},
            {'initialAuditLane': 'ColdRecovery', 'currentAuditLane': 'ColdRecovery', 'fastVisits': 1, 'coldRecoveryVisits': 100},
            {'initialAuditLane': 'unknown', 'currentAuditLane': 'ColdRecovery', 'fastVisits': 0, 'coldRecoveryVisits': 100},
            {'initialAuditLane': 'Fast', 'currentAuditLane': 'None', 'fastVisits': 100, 'coldRecoveryVisits': 0},
        ):
            with self.subTest(changes=changes):
                result = self.analyze([subject(**changes)])
                self.assertEqual(result['status'], 'invalid')
                self.assertIsNone(result['population'])

    def test_retired_lane_none_keeps_subject_and_censored_exposure(self):
        result = self.analyze([subject(retired=1, removed=1, auditMemberAtEnd=0,
                                      neverObservedChange=0, exitStatus='retired',
                                      initialAuditLane='ColdRecovery', currentAuditLane='None',
                                      fastVisits=3, coldRecoveryVisits=97)])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['censoredUnique'], 1)
        self.assertEqual(result['population']['auditLanes']['currentLaneUnique']['None'], 1)
        self.assertEqual(result['population']['auditLanes']['visits'], 100)

    def test_scheduler_policy_and_rates_report_known_missing_and_actual_capture_duration(self):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject(initialAuditLane='ColdRecovery', currentAuditLane='ColdRecovery',
                                                 fastVisits=0, coldRecoveryVisits=100)])
            with pathlib.Path(str(metrics) + '.provenance.txt').open('a', encoding='utf-8') as stream:
                stream.write('coldRecovery.enabled=True\ncoldRecovery.sweepSeconds=10\n'
                             'coldRecovery.pauseSeconds=10\ncoldRecovery.perFrameCap=32\n'
                             'coldRecovery.sharedAuditBudgetMs=0.15\ncoldRecovery.captureSeconds=20\n')
            counters = {'AuditVisits': 100, 'FastAuditVisits': 0, 'ColdRecoveryVisits': 100,
                        'ColdRecoverySweepsStarted': 1, 'ColdRecoverySweepsCompleted': 1,
                        'ColdRecoveryPauseFrames': 200, 'ColdRecoveryOverrunFrames': 0,
                        'ColdRecoveryPromotions': 0}
            with pathlib.Path(str(metrics) + '.totals.csv').open('w', newline='', encoding='utf-8') as stream:
                writer = csv.writer(stream)
                writer.writerow(['counter', 'unit', 'cumulative', 'sampledCumulative', 'unsampledFinalDelta'])
                for name, value in counters.items():
                    writer.writerow([name, 'count', value, value, 0])
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'complete', result['errors'])
            scheduler = result['coldRecoveryScheduler']
            self.assertEqual(scheduler['policy']['status'], 'available')
            self.assertIs(scheduler['policy']['known']['enabled'], True)
            self.assertEqual(scheduler['policy']['missing'], [])
            self.assertEqual(scheduler['effort']['known'], counters)
            self.assertEqual(scheduler['effort']['perCaptureSecond']['ColdRecoveryVisits'], 5)
            self.assertEqual(scheduler['effort']['perCaptureSecond']['ColdRecoverySweepsCompleted'], 0.05)
            self.assertEqual(scheduler['effort']['rateDenominatorSeconds'], 20)
            self.assertEqual(scheduler['policyByBoundary']['start']['status'], 'unavailable')
            # Counter conservation is checked independently of per-subject conservation.
            totals = pathlib.Path(str(metrics) + '.totals.csv')
            totals.write_text(totals.read_text().replace('AuditVisits,count,100,', 'AuditVisits,count,101,'), encoding='utf-8')
            self.assertEqual(audit.analyze(metrics)['status'], 'invalid')

    def test_partial_policy_is_not_assumed_default_or_disabled(self):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject()])
            with pathlib.Path(str(metrics) + '.provenance.txt').open('a', encoding='utf-8') as stream:
                stream.write('coldRecovery.enabled=False\ncoldRecovery.pauseSeconds=0\n')
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'complete', result['errors'])
            policy = result['coldRecoveryScheduler']['policy']
            self.assertEqual(policy['status'], 'partial')
            self.assertEqual(policy['known'], {'enabled': False, 'pauseSeconds': 0})
            self.assertIn('sweepSeconds', policy['missing'])
            self.assertIsNone(result['coldRecoveryScheduler']['effort']['rateDenominatorSeconds'])
    def test_repeated_visits_are_one_subject_and_csv_names_round_trip(self):
        row = subject(visits=1000, coldVisits=1000)
        result = self.analyze([row])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['uniqueSubjects'], 1)
        self.assertEqual(result['population']['repeatedVisitsBeyondFirst'], 999)
        self.assertEqual(result['population']['visitsToSubjectsWithNoObservedPolicyRecovery'], 1000)
        self.assertIsNone(result['population']['auditTimeForSubjectsWithNoObservedPolicyRecoveryMs'])
        self.assertEqual(result['topRepeatedSubjects'][0]['rendererPath'], row['rendererPath'])
        self.assertTrue(any(r.get('sha256') for r in result['inputs']))

    def test_reused_slots_renderer_ids_and_engine_epochs_remain_distinct(self):
        result = self.analyze([subject(entryIndex=0), subject(2, entryIndex=0, incarnation=2, cohort='addition'),
                               subject(3, engineEpoch=2, entryIndex=0)])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['uniqueSubjects'], 3)
        self.assertEqual(result['population']['baselineUnique'], 2)
        self.assertEqual(result['population']['addedUnique'], 1)
        self.assertEqual(len(result['observedWindow']['engines']), 2)

    def test_cold_policy_denominator_excludes_eligible_query_invalid_and_additions(self):
        recovered = dict(currentReason='Eligible', currentQueryValid=1, policyRecoveryEvents=1,
                         queryRecoveryEvents=1, everPolicyEligible=1, everQueryValid=1,
                         everSuppressedAfterRecovery=1, neverObservedChange=0,
                         reasonChanges=1, queryChanges=1, hideEvents=1, currentQueryInvalidReason='valid')
        eligible = dict(recovered, initialReason='Eligible', policyRecoveryEvents=0,
                        everPolicyEligible=0, reasonChanges=0, initialQueryInvalidReason='native-disabled')
        result = self.analyze([subject(**recovered), subject(2, **eligible), subject(3, cohort='addition', **recovered)])
        self.assertEqual(result['status'], 'complete', result['errors'])
        population = result['population']
        self.assertEqual(population['baselineColdPolicyIneligibleDenominator'], 1)
        self.assertEqual(population['baselineColdPolicyIneligibleObservedPolicyRecoveryUnique'], 1)
        self.assertEqual(population['baselineColdPolicyIneligibleObservedQueryRecoveryUnique'], 1)
        self.assertEqual(population['baselineColdPolicyIneligibleSubsequentlySuppressedUnique'], 1)
        self.assertEqual(population['baselineColdPolicyEligibleQueryInvalidUnique'], 1)

    def test_visit_weighting_uses_baseline_cold_ineligible_cohort_only(self):
        result = self.analyze([
            subject(),
            subject(2, initialReason='Eligible', currentReason='Eligible', visits=10000, coldVisits=10000),
            subject(3, cohort='addition', visits=20000, coldVisits=20000),
            subject(4, visits=30, coldVisits=30, currentReason='Eligible', policyRecoveryEvents=1,
                    everPolicyEligible=1, reasonChanges=1, neverObservedChange=0),
            subject(5, visits=40, coldVisits=40, currentReason='Eligible', boundaryPolicyRecoveryEvents=1,
                    reasonChanges=1, neverObservedChange=0),
        ])
        self.assertEqual(result['status'], 'complete', result['errors'])
        population = result['population']
        self.assertEqual(population['baselineColdPolicyIneligibleDenominator'], 3)
        self.assertEqual(population['baselineColdPolicyIneligibleVisits'], 170)
        self.assertEqual(population['baselineColdPolicyIneligibleVisitsWithObservedRuntimePolicyRecovery'], 30)
        self.assertEqual(population['baselineColdPolicyIneligibleVisitsWithBoundaryOnlyPolicyRecovery'], 40)
        self.assertEqual(population['baselineColdPolicyIneligibleVisitsWithoutObservedRuntimePolicyRecovery'], 140)
        self.assertEqual(population['baselineColdPolicyIneligibleVisitsWithNoObservedPolicyRecovery'], 100)
        self.assertEqual(population['baselineColdPolicyIneligibleRepeatedVisitsWithNoObservedPolicyRecoveryBeyondFirst'], 99)

    def test_unvisited_deferred_and_retired_are_not_unchanged(self):
        result = self.analyze([
            subject(visits=0, coldVisits=0, fullChecks=0, firstVisitFrame=-1, lastVisitFrame=-1,
                    firstVisitSeconds=-1, lastVisitSeconds=-1, neverObservedChange=0),
            subject(2, visits=10, coldVisits=10, deferredVisits=10, fullChecks=0, neverObservedChange=0),
            subject(3, retired=1, removed=1, auditMemberAtEnd=0, neverObservedChange=0, exitStatus='retired'),
        ])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['unvisitedUnique'], 1)
        self.assertEqual(result['population']['onlyDeferredUnique'], 1)
        self.assertEqual(result['population']['neverObservedChangeUnique'], 0)
        self.assertEqual(result['population']['retiredUnique'], 1)
        self.assertEqual(result['population']['removedUnique'], 1)

    def test_duplicate_rows_and_missing_schema_are_invalid_not_zero_census(self):
        result = self.analyze([subject(), subject()])
        self.assertEqual(result['status'], 'invalid')
        self.assertIsNone(result['population'])
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject()])
            pathlib.Path(str(metrics) + '.audit-population.csv').write_text('visits\n100\n', encoding='utf-8')
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'invalid')
            self.assertIsNone(result['population'])
            self.assertIn('missing headers', result['errors'][0])

    def test_boundary_native_change_is_not_unchanged_or_runtime_recovery(self):
        result = self.analyze([subject(boundaryStateChanges=1, currentActive=0, neverObservedChange=0)])
        self.assertEqual(result['status'], 'complete', result['errors'])
        self.assertEqual(result['population']['neverObservedChangeUnique'], 0)
        self.assertEqual(result['population']['boundaryNativeOrIdentityDifferenceUnique'], 1)
        self.assertEqual(result['population']['observedPolicyRecoveryAnyCohortUnique'], 0)

    def test_premature_engine_or_capture_end_is_censored_not_unchanged(self):
        for status in ('engine-cutover', 'engine-disposed', 'capture-disposed'):
            with self.subTest(status=status):
                with tempfile.TemporaryDirectory() as directory:
                    metrics = export(directory, [subject(exitStatus=status, neverObservedChange=0)], exit_status=status)
                    result = audit.analyze(metrics)
                    self.assertEqual(result['status'], 'complete', result['errors'])
                    population = result['population']
                    self.assertEqual(population['neverObservedChangeUnique'], 0)
                    self.assertEqual(population['engineEndedCensoredUnique'], int(status.startswith('engine-')))
                    self.assertEqual(population['censoredUnique'], 1)
                    self.assertEqual(population['baselineColdPolicyIneligibleCensoredUnique'], 1)
                    self.assertEqual(population['visitedUnique'], 1)
                    self.assertEqual(population['fullCheckedUnique'], 1)
                    self.assertEqual(population['observedExposureSubjectSeconds'], 10)
                    export(directory, [subject(exitStatus=status, neverObservedChange=1)], exit_status=status)
                    mislabeled = audit.analyze(metrics)
                    self.assertEqual(mislabeled['status'], 'invalid')
                    self.assertIsNone(mislabeled['population'])

    def test_absent_engine_is_unavailable_not_zero_population(self):
        result = self.analyze([])
        self.assertEqual(result['status'], 'unavailable', result['errors'])
        self.assertIsNone(result['population'])

    def test_real_start_and_stop_export_pairs_use_stop_status(self):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject()])
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'complete', result['errors'])
            self.assertEqual(result['exportStatus']['boundary'], 'stop')
            self.assertEqual(result['exportStatus']['boundaries']['start']['status'], 'ok')
            path = pathlib.Path(str(metrics) + '.provenance.txt')
            start, stop = path.read_text(encoding='utf-8').split('boundary=stop\n')
            stop = stop.replace('auditPopulation.exportStatus=ok', 'auditPopulation.exportStatus=incomplete')
            stop = stop.replace('auditPopulation.exportError=', 'auditPopulation.exportError=IOException: disk full')
            path.write_text(start + 'boundary=stop\n' + stop, encoding='utf-8')
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'incomplete')
            self.assertEqual(result['exportStatus']['boundaries']['start']['status'], 'ok')
            self.assertEqual(result['exportStatus']['boundaries']['stop']['status'], 'incomplete')
            self.assertIsNone(result['population'])
            self.assertIn('disk full', result['errors'][0])

    def test_duplicate_export_keys_within_either_boundary_are_invalid(self):
        for boundary in ('start', 'stop'):
            for key in ('auditPopulation.exportStatus=ok', 'auditPopulation.exportError='):
                with self.subTest(boundary=boundary, key=key):
                    with tempfile.TemporaryDirectory() as directory:
                        metrics = export(directory, [subject()])
                        path = pathlib.Path(str(metrics) + '.provenance.txt')
                        text = path.read_text(encoding='utf-8')
                        marker = 'boundary=' + boundary + '\n'
                        path.write_text(text.replace(marker, marker + key + '\n'), encoding='utf-8')
                        result = audit.analyze(metrics)
                        self.assertEqual(result['status'], 'invalid')
                        self.assertIsNone(result['population'])
                        self.assertIn('within ' + boundary, result['errors'][0])

    def test_missing_or_contradictory_completed_stop_is_not_complete(self):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject()])
            path = pathlib.Path(str(metrics) + '.provenance.txt')
            text = path.read_text(encoding='utf-8')
            path.write_text(text.split('boundary=stop\n')[0], encoding='utf-8')
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'incomplete')
            self.assertIsNone(result['population'])
            start, stop = text.split('boundary=stop\n')
            stop = stop.replace('auditPopulation.exportError=', 'auditPopulation.exportError=unexpected error')
            path.write_text(start + 'boundary=stop\n' + stop, encoding='utf-8')
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'invalid')
            self.assertIsNone(result['population'])
            self.assertIn('contradictory', result['errors'][0])

    def test_summary_disagreement_is_invalid(self):
        with tempfile.TemporaryDirectory() as directory:
            metrics = export(directory, [subject()])
            path = pathlib.Path(str(metrics) + '.audit-summary.csv')
            with path.open(newline='', encoding='utf-8') as stream:
                rows = list(csv.DictReader(stream))
            rows[1]['baselineUnique'] = '999'
            with path.open('w', newline='', encoding='utf-8') as stream:
                writer = csv.DictWriter(stream, fieldnames=audit.SUMMARY_FIELDS)
                writer.writeheader()
                writer.writerows(rows)
            result = audit.analyze(metrics)
            self.assertEqual(result['status'], 'invalid')
            self.assertIsNone(result['population'])


if __name__ == '__main__':
    unittest.main()
