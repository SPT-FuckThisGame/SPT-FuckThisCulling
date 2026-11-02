using System;
using System.Collections.Generic;

namespace FuckThisCulling.UnitTests;

// Scalar policy model: each lane owns its own state; no packed production helpers.
internal sealed class DeltaCacheReference
{
    private sealed class Lane
    {
        internal bool Eligible;
        internal bool Owned;
        internal bool Forced;
        internal bool Action;
        internal byte Kind;
        internal byte State;
        internal byte Tiny;
        internal int Counted = -1;
    }
    internal readonly record struct Change(int Index, byte Previous, byte Current);
    private readonly Lane[] _lanes;
    private readonly bool[] _initialized;
    private readonly bool _actionFiltering;
    private readonly bool _tinyFiltering;
    internal readonly List<Change> Changes = new List<Change>();
    internal readonly int[] FrustumCounts = new int[3];
    internal int RawChangedCount;
    internal DeltaCacheReference(int count, bool actions, bool tiny = false)
    {
        _lanes = new Lane[count];
        for (int i = 0; i < count; i++)
            _lanes[i] = new Lane();
        _initialized = new bool[(count + 3) / 4];
        _actionFiltering = actions;
        _tinyFiltering = tiny;
    }
    internal void Configure(int index, byte kind, bool eligible)
    {
        if (kind >= 3)
            eligible = false;
        var lane = _lanes[index];
        if (lane.Eligible == eligible && (!eligible || lane.Kind == kind))
            return;
        lane.Tiny = 0;
        lane.Counted = -1;
        lane.Eligible = eligible;
        lane.Kind = kind;
        lane.Forced = true;
    }
    internal void SetOwned(int index, bool owned)
    {
        var lane = _lanes[index];
        if (lane.Owned == owned)
            return;
        lane.Owned = owned;
        if (_initialized[index / 4] && lane.State == 3)
            lane.Forced = true;
    }
    internal void Invalidate(int index)
    {
        var lane = _lanes[index];
        lane.Tiny = 0;
        lane.Counted = -1;
        lane.Forced = true;
    }
    internal void Reset()
    {
        Array.Clear(_initialized);
        foreach (var lane in _lanes)
        {
            lane.Forced = lane.Action = false;
            lane.Counted = -1;
            lane.Tiny = 0;
        }
    }
    internal void PrimeOutside()
    {
        Array.Fill(_initialized, true);
        foreach (var lane in _lanes)
        {
            lane.State = 3;
            lane.Action = lane.Owned;
            lane.Forced = false;
            lane.Counted = -1;
            lane.Tiny = 0;
        }
    }
    internal byte GetRawState(int index) => _initialized[index / 4] ? _lanes[index].State : (byte)255;
    internal void Consume(byte[] raw, IReadOnlyList<int> scope)
    {
        Changes.Clear();
        RawChangedCount = 0;
        foreach (int word in scope)
        {
            bool seen = _initialized[word];
            for (int i = word * 4; i < Math.Min(_lanes.Length, word * 4 + 4); i++)
            {
                var lane = _lanes[i];
                int state = raw[i] % 4;
                int reason = raw[i] / 4;
                byte effective = (byte)state;
                if (_tinyFiltering && lane.Eligible && lane.Kind == 0)
                {
                    if (state == 1 && reason == 33)
                    {
                        lane.Tiny |= 1;
                        if (lane.Tiny >= 2)
                            effective = 0;
                    }
                    else if (state == 0 && (reason == 0 || reason == 19 || reason >= 23 && reason <= 29) && lane.Tiny != 0)
                        lane.Tiny = 2;
                    else
                        lane.Tiny = 0;
                }
                bool action = effective == 1 || (effective == 3 && lane.Owned);
                bool rawChanged = !seen || effective != lane.State || lane.Forced;
                if (rawChanged && (!_actionFiltering || lane.Eligible))
                    RawChangedCount++;
                bool emit = _actionFiltering ? lane.Eligible && (!seen || lane.Forced || action != lane.Action) : rawChanged;
                if (emit)
                    Changes.Add(new Change(i, seen && !lane.Forced ? lane.State : (byte)255, effective));
                lane.State = effective;
                lane.Action = action;
                lane.Forced = false;
                lane.Counted = lane.Eligible && effective != 3 ? lane.Kind : -1;
            }
            _initialized[word] = true;
        }
        Array.Clear(FrustumCounts);
        foreach (var lane in _lanes)
            if (lane.Counted >= 0)
                FrustumCounts[lane.Counted]++;
    }
}
