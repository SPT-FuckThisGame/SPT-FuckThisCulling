using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FuckThisCulling.Engine;
using static FuckThisCulling.Diagnostics.DiagnosticFormat;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// The audit-population studies of one <see cref="RuntimeMetrics"/> capture: one <see cref="AuditStudy"/> per attached engine, the engine
/// currently attached, the capture-unique subject counter and the sidecar export. Main-thread only.
/// </summary>
internal sealed class AuditCapture
{
    private readonly List<AuditStudy> _studies = new List<AuditStudy>();
    private readonly AuditPolicySnapshot _policy = new AuditPolicySnapshot();
    private VisibilityEngine _engine;
    private int _epoch;
    private long _subjects;
    private string _exportError = "";

    /// <summary>Policy of the last attached engine, as of the last attach/detach boundary.</summary>
    internal AuditPolicySnapshot Policy => _policy;

    /// <summary>Next capture-unique audit subject id.</summary>
    internal long NextSubject() => ++_subjects;

    /// <summary>Ends the previous engine's study with engine-cutover and starts a study for <paramref name="engine"/> (null only ends).</summary>
    internal void Attach(RuntimeMetrics owner, VisibilityEngine engine)
    {
        if (ReferenceEquals(_engine, engine))
            return;
        _engine?.EndAuditPopulation("engine-cutover");
        _engine = engine;
        if (engine != null)
        {
            _policy.Capture(engine);
            _studies.Add(engine.BeginAuditPopulation(owner, ++_epoch));
        }
    }

    /// <summary>Snapshots the policy and releases <paramref name="engine"/> when it is the attached one.</summary>
    internal void Detach(VisibilityEngine engine)
    {
        if (ReferenceEquals(_engine, engine))
        {
            _policy.Capture(engine);
            _engine = null;
        }
    }

    /// <summary>Ends the attached engine's study with <paramref name="status"/>.</summary>
    internal void Close(string status)
    {
        _engine?.EndAuditPopulation(status);
        _engine = null;
    }

    /// <summary>Writes the population and summary sidecars next to <paramref name="output"/>.</summary>
    internal void Write(string output, RuntimeMetrics owner)
    {
        using (var writer = new StreamWriter(output + ".audit-population.csv"))
        {
            writer.WriteLine(AuditStudy.PopulationHeader);
            foreach (var study in _studies)
                study.WritePopulation(writer);
        }
        using (var writer = new StreamWriter(output + ".audit-summary.csv"))
        {
            writer.WriteLine(AuditStudy.SummaryHeader);
            if (_studies.Count == 0)
                writer.WriteLine("0,__capture__,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0," + R(owner.AuditSeconds) + ",0,-1,complete,,no-engine");
            foreach (var study in _studies)
                study.WriteSummary(writer);
        }
    }

    /// <summary>Marks the export failed: records the error and flags every study incomplete.</summary>
    internal void Fail(Exception ex)
    {
        _exportError = ex.GetType().Name + ": " + ex.Message;
        foreach (var study in _studies)
            study.Failed(ex);
    }

    /// <summary>Appends the export status/error provenance lines.</summary>
    internal void AppendExportStatus(StringBuilder b)
    {
        b.AppendLine("auditPopulation.exportStatus=" + (_exportError.Length == 0 ? "ok" : "incomplete")).AppendLine("auditPopulation.exportError=" + _exportError);
    }

    /// <summary>Appends one provenance line per study.</summary>
    internal void AppendStudies(StringBuilder b)
    {
        for (int i = 0; i < _studies.Count; i++)
            b.AppendLine("auditPopulation.study." + i + ".status=" + _studies[i].Status + ";error=" + _studies[i].Error +
                ";boundaryMs=" + R(_studies[i].BoundaryMs) + ";baselineBoundaryMs=" + R(_studies[i].BaselineBoundaryMs) +
                ";finalBoundaryMs=" + R(_studies[i].FinalBoundaryMs));
    }
}
