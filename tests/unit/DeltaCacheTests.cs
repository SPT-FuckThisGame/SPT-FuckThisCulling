using System;
using System.Collections.Generic;
using FuckThisCulling.Engine;

namespace FuckThisCulling.UnitTests;

internal static class DeltaCacheTests
{
    private sealed class Consumer
    {
        internal readonly string Name;
        internal readonly VisibilityDeltaCache Cache;
        internal readonly DeltaCacheReference Reference;
        internal readonly uint[] Previous;
        internal readonly bool[] NeedsBaseline;
        internal Consumer(string name, int count, bool actions, bool tiny = false)
        {
            Name = name;
            Cache = new VisibilityDeltaCache(count);
            Reference = new DeltaCacheReference(count, actions, tiny);
            Previous = new uint[(count + 3) / 4];
            NeedsBaseline = new bool[Previous.Length];
            if (actions)
                Cache.EnableActionFiltering();
            if (tiny)
                Cache.SetTinyHoleFiltering(true);
        }
    }
    private static void Configure(Consumer[] consumers, int index, byte kind, bool eligible)
    {
        foreach (var c in consumers)
        {
            c.Cache.Configure(index, kind, eligible);
            c.Reference.Configure(index, kind, eligible);
        }
    }
    private static void Own(Consumer[] consumers, int index, bool owned)
    {
        foreach (var c in consumers)
        {
            c.Cache.SetOwned(index, owned);
            c.Reference.SetOwned(index, owned);
        }
    }
    private static void Setup(Random random, int count, Consumer[] consumers)
    {
        for (int i = 0; i < count; i++)
        {
            Configure(consumers, i, (byte)random.Next(3), random.NextDouble() < .7);
            if (random.NextDouble() < .3)
                Own(consumers, i, true);
        }
    }
    // 0 = no baseline change, 1 = reset, 2 = outside-prime.
    private static int MutateMetadata(Random random, int count, Consumer[] consumers, HashSet<int> pending = null, int cap = int.MaxValue)
    {
        if (count != 0 && random.NextDouble() < .15)
            for (int n = random.Next(1, 9); n > 0; n--)
            {
                int index = random.Next(count);
                if (pending != null && !pending.Contains(index / 4) && pending.Count >= cap)
                    continue;
                pending?.Add(index / 4);
                switch (random.Next(3))
                {
                    case 0:
                        Configure(consumers, index, (byte)random.Next(5), random.NextDouble() < .7);
                        break;
                    case 1:
                        Own(consumers, index, random.Next(2) == 0);
                        break;
                    default:
                        foreach (var c in consumers)
                        {
                            c.Cache.Invalidate(index);
                            c.Reference.Invalidate(index);
                        }
                        break;
                }
            }
        int baseline = random.NextDouble() < .02 ? 1 : 0;
        if (baseline == 1)
            foreach (var c in consumers)
            {
                c.Cache.Reset();
                c.Reference.Reset();
            }
        if (random.NextDouble() < .02)
        {
            foreach (var c in consumers)
            {
                c.Cache.PrimeOutside();
                c.Reference.PrimeOutside();
            }
            baseline = 2;
        }
        if (baseline != 0)
            pending?.Clear();
        return baseline;
    }
    private static void MutateRaw(Random random, byte[] raw, bool tiny, int cap = int.MaxValue, HashSet<int> pending = null)
    {
        if (raw.Length == 0)
            return;
        int[] options = { 0, 1, 5, raw.Length / 10, raw.Length };
        int mutations = Math.Min(cap, options[random.Next(options.Length)]);
        // 0 and 19/23..29 are the visible reasons (EvaluateBox diagnostics); 5 and 40 reset tiny-hole history like any other non-visible byte.
        int[] reasons = { 0, 33, 5, 40, 19, 23, 29 };
        for (int n = 0; n < mutations; n++)
        {
            int index = random.Next(raw.Length);
            int state = random.Next(4);
            int reason = tiny ? reasons[random.Next(reasons.Length)] : random.Next(63);
            if (pending != null && !pending.Contains(index / 4) && pending.Count >= cap)
                continue;
            pending?.Add(index / 4);
            if (!tiny && reason >= 33)
                reason++;
            raw[index] = (byte)(state + 4 * reason);
        }
    }
    private static uint[] Pack(byte[] raw)
    {
        var result = new uint[(raw.Length + 3) / 4];
        for (int i = 0; i < raw.Length; i++)
            result[i / 4] |= (uint)raw[i] << ((i % 4) * 8);
        return result;
    }
    private static List<int> All(int words)
    {
        var result = new List<int>(words);
        for (int word = 0; word < words; word++)
            result.Add(word);
        return result;
    }
    private static uint[] Packet(
        Random random, uint[] words, uint[] previous, IReadOnlyList<int> scope, int count, int token, int predecessor,
        bool full = false, int extraCap = int.MaxValue, bool[] baseline = null)
    {
        int length = scope.Count;
        int maskOffset = 4 + length + 1;
        var packet = new uint[maskOffset + (length + 31) / 32];
        packet[0] = packet[1] = (uint)count;
        packet[3] = (uint)token;
        packet[4 + length] = unchecked((uint)predecessor);
        int extras = 0;
        for (int local = 0; local < length; local++)
        {
            int word = scope[local];
            packet[4 + local] = words[word];
            bool changed = (full ? words[word] : words[word] & 0x03030303u) != (full ? previous[word] : previous[word] & 0x03030303u);
            bool extra = random.NextDouble() < .05 && extras < extraCap;
            if (extra)
                extras++;
            if (changed || extra || (baseline != null && baseline[word]))
                packet[maskOffset + local / 32] |= 1u << (local % 32);
        }
        return packet;
    }
    private static string Difference(Consumer consumer, int count)
    {
        var cache = consumer.Cache;
        var reference = consumer.Reference;
        int shared = Math.Min(cache.ChangedCount, reference.Changes.Count);
        for (int n = 0; n < shared; n++)
        {
            var change = reference.Changes[n];
            if (cache.ChangedIndices[n] != change.Index)
                return $"index[{n}] expected={change.Index} actual={cache.ChangedIndices[n]}";
            if (cache.PreviousStates[n] != change.Previous)
                return $"index={change.Index} PreviousStates expected={change.Previous} actual={cache.PreviousStates[n]}";
            if (cache.CurrentStates[n] != change.Current)
                return $"index={change.Index} CurrentStates expected={change.Current} actual={cache.CurrentStates[n]}";
        }
        if (cache.ChangedCount != reference.Changes.Count)
            return $"index={shared} ChangedCount expected={reference.Changes.Count} actual={cache.ChangedCount}";
        if (cache.RawChangedCount != reference.RawChangedCount)
            return $"index=none RawChangedCount expected={reference.RawChangedCount} actual={cache.RawChangedCount}";
        for (int kind = 0; kind < 3; kind++)
            if (cache.FrustumCounts[kind] != reference.FrustumCounts[kind])
                return $"index=none FrustumCounts[{kind}] expected={reference.FrustumCounts[kind]} actual={cache.FrustumCounts[kind]}";
        for (int i = 0; i < count; i++)
            if (cache.GetRawState(i) != reference.GetRawState(i))
                return $"index={i} GetRawState expected={reference.GetRawState(i)} actual={cache.GetRawState(i)}";
        return null;
    }
    private static void AssertConsumer(Consumer consumer, int count)
    {
        string difference = Difference(consumer, count);
        Program.Check(difference == null, consumer.Name + " " + difference);
    }
    internal static void Randomized()
    {
        int divergences = 0;
        int[] counts = { 0, 1, 3, 4, 5, 31, 127, 128, 129, 1023, 1031, 4100 };
        foreach (int count in counts)
            for (int seed = 1; seed <= 60; seed++)
            {
                var random = new Random(seed);
                bool actions = seed % 2 == 0;
                int words = (count + 3) / 4;
                var linear = new Consumer("L", count, actions);
                var masked = new Consumer("M", count, actions);
                var negative = new Consumer("M-prime", count, actions);
                Consumer[] consumers = { linear, masked, negative };
                Setup(random, count, consumers);
                var raw = new byte[count];
                var generated = new uint[words];
                var all = All(words);
                int predecessor = -1;
                int lastConsumedToken = -1;
                bool diverged = false;
                for (int step = 0; step < 40; step++)
                {
                    Program.Context = $"seed={seed} step={step} count={count}";
                    int baseline = MutateMetadata(random, count, consumers);
                    // Production resets the predecessor chain at the ownership baseline.
                    if (baseline != 0)
                    {
                        lastConsumedToken = -1;
                        foreach (var c in consumers)
                            Array.Fill(c.NeedsBaseline, true);
                    }
                    MutateRaw(random, raw, false);
                    if (count != 0 && random.NextDouble() < .05)
                    {
                        int index = random.Next(count);
                        foreach (var c in consumers)
                            c.Cache.MarkGpuRepair(index);
                    }
                    uint[] packed = Pack(raw);
                    int token = step + 1;
                    uint[] maskPacket = Packet(random, packed, generated, all, count, token, predecessor);
                    bool dropped = random.NextDouble() < .1;
                    if (!dropped)
                    {
                        foreach (var c in consumers)
                        {
                            c.Reference.Consume(raw, all);
                            if (c == linear)
                                c.Cache.Update(maskPacket, 4);
                            else if (c == masked)
                            {
                                c.Cache.AdvanceGpuRepairs();
                                bool chain = lastConsumedToken >= 0 && predecessor == lastConsumedToken;
                                if (chain)
                                    c.Cache.UpdateGpuMask(maskPacket, 4 + words + 1, 4);
                                else
                                    c.Cache.Update(maskPacket, 4);
                            }
                            else if (c == negative)
                            {
                                var packet = Packet(random, packed, generated, all, count, token, predecessor, baseline: c.NeedsBaseline);
                                c.Cache.AdvanceGpuRepairs();
                                c.Cache.UpdateGpuMask(packet, 4 + words + 1, 4);
                            }
                            if (c == negative)
                                diverged |= Difference(c, count) != null;
                            else
                                AssertConsumer(c, count);
                            foreach (int word in all)
                            {
                                c.Previous[word] = packed[word];
                                c.NeedsBaseline[word] = false;
                            }
                        }
                        lastConsumedToken = token;
                    }
                    generated = packed;
                    predecessor = token;
                }
                if (diverged)
                    divergences++;
            }
        Program.Check(divergences > 0, "index=none negative control did not detect predecessor gaps");
        Console.WriteLine($"DELTA_NEGATIVE_CONTROL divergences={divergences}");
    }
    internal static void TinyHoles()
    {
        foreach (int count in new[] { 5, 129, 1031 })
            for (int seed = 1; seed <= 40; seed++)
            {
                var random = new Random(seed);
                var consumer = new Consumer("tiny-sparse", count, seed % 2 == 0, tiny: true);
                Consumer[] consumers = { consumer };
                Setup(random, count, consumers);
                var raw = new byte[count];
                int words = (count + 3) / 4;
                int budget = Math.Max(32, words / 8);
                var all = All(words);
                var pendingRaw = new HashSet<int>();
                var pendingMetadata = new HashSet<int>();
                for (int step = 0; step < 40; step++)
                {
                    Program.Context = $"seed={seed} step={step} count={count} tiny";
                    int baseline = MutateMetadata(random, count, consumers, pendingMetadata, budget / 4);
                    if (baseline == 2)
                    {
                        // Prime establishes an outside baseline, not a consumed GPU packet.
                        // Match that producer baseline before exercising sparse updates.
                        Array.Fill(raw, (byte)3);
                        Array.Copy(Pack(raw), consumer.Previous, words);
                        pendingRaw.Clear();
                    }
                    bool initialized = consumer.Cache.GetRawState(0) != 255;
                    MutateRaw(random, raw, true, budget / 4, pendingRaw);
                    if (random.NextDouble() < .05)
                    {
                        int index = random.Next(count);
                        int word = index / 4;
                        if (pendingMetadata.Contains(word) || pendingMetadata.Count < budget / 4)
                        {
                            pendingMetadata.Add(word);
                            consumer.Cache.MarkGpuRepair(index);
                        }
                    }
                    uint[] packed = Pack(raw);
                    if (random.NextDouble() < .1)
                        continue;
                    var packet = Packet(random, packed, consumer.Previous, all, count, step + 1, step, full: true, extraCap: budget / 4);
                    consumer.Reference.Consume(raw, all);
                    consumer.Cache.AdvanceGpuRepairs();
                    consumer.Cache.UpdateGpuMask(packet, 4 + words + 1, 4);
                    AssertConsumer(consumer, count);
                    if (initialized)
                    {
                        Program.Check(consumer.Cache.LastScanMode == 2, "tiny-sparse index=none LastScanMode expected=2 actual=" + consumer.Cache.LastScanMode);
                        Program.Check(consumer.Cache.ScannedWords <= budget, "tiny-sparse index=none dirty word budget exceeded");
                    }
                    Array.Copy(packed, consumer.Previous, words);
                    pendingRaw.Clear();
                    pendingMetadata.Clear();
                }
            }
    }
    // A view change clears the tiny-hole history; held-visible lanes are revisited only when the next packet moves them off the applied state, and
    // ResetTinyHoleHistory(false) discards revisits that are still pending. Runs on the linear and the GPU-mask scan (40 lanes: ten words, so the linear
    // scan's unrolled path runs).
    internal static void TinyHoleResetRevisits()
    {
        const int count = 40, lane = 5, words = count / 4, maskOffset = 4 + words + 1;
        uint[] Pack(byte[] raw, bool markWord)
        {
            var packed = new uint[maskOffset + 1];
            for (int i = 0; i < count; i++)
                packed[4 + i / 4] |= (uint)raw[i] << ((i % 4) * 8);
            if (markWord)
                packed[maskOffset] |= 1u << (lane / 4);
            return packed;
        }
        void Scan(VisibilityDeltaCache cache, byte[] raw, bool markWord, bool sparse, bool revisits)
        {
            var packed = Pack(raw, markWord);
            if (revisits)
                cache.ApplyTinyHoleRevisits(packed);
            if (sparse)
                cache.UpdateGpuMask(packed, maskOffset);
            else
                cache.Update(packed);
        }
        // Leaves the lane held visible: claim seen (1/33), contradicted by a visible result, then optionally a repeated claim that the hold filters to visible.
        VisibilityDeltaCache Held(byte[] raw, bool sparse, bool claimWhileHeld)
        {
            var cache = new VisibilityDeltaCache(count);
            for (int i = 0; i < count; i++)
                cache.Configure(i, 0, true);
            cache.EnableActionFiltering();
            cache.SetTinyHoleFiltering(true);
            Array.Fill(raw, (byte)3);
            Scan(cache, raw, true, sparse, false);
            raw[lane] = 0x85;
            Scan(cache, raw, true, sparse, false);
            raw[lane] = 0x60;
            Scan(cache, raw, true, sparse, false);
            if (claimWhileHeld)
            {
                raw[lane] = 0x85;
                Scan(cache, raw, true, sparse, false);
            }
            Program.Check(cache.tinyHeld == 1 && cache.GetRawState(lane) == 0, "tiny-reset index=" + lane + " lane is held visible with its applied state 0");
            return cache;
        }
        foreach (bool sparse in new[] { false, true })
        {
            string mode = sparse ? "sparse" : "linear";

            // (a) The packet leaves the held lane on its applied state 0: nothing is forced, visited or reported.
            Program.Context = "seed=deterministic step=tiny-reset-same count=" + count + " " + mode;
            var raw = new byte[count];
            var cache = Held(raw, sparse, false);
            cache.ResetTinyHoleHistory(true);
            Program.Check(cache.tinyHeld == 0, "tiny-reset index=" + lane + " reset zeroes the held count");
            Scan(cache, raw, false, sparse, true);
            Program.Check(
                cache.ChangedCount == 0 && cache.ExaminedWords == 0 && cache.LastForcedWords == 0,
                "tiny-reset index=" + lane + " held lane that stays on its applied state is not forced, examined or reported; changed=" + cache.ChangedCount + " examined=" + cache.ExaminedWords);

            // (b) A repeated 1/33 claim, or an uncertain/outside result, moves the lane off its applied state: the revisit is forced and reported fresh.
            foreach (byte next in new byte[] { 0x85, 2, 3 })
            {
                Program.Context = "seed=deterministic step=tiny-reset-forced next=" + next + " count=" + count + " " + mode;
                cache = Held(raw, sparse, next == 0x85);
                cache.ResetTinyHoleHistory(true);
                raw[lane] = next;
                Scan(cache, raw, next != 0x85, sparse, true);
                Program.Check(
                    cache.ChangedCount == 1 && cache.ChangedIndices[0] == lane && cache.PreviousStates[0] == 255 && cache.CurrentStates[0] == (next & 3),
                    "tiny-reset index=" + lane + " held lane that leaves its applied state is forced and reported; changed=" + cache.ChangedCount);
                Program.Check(cache.tinyHeld == 0, "tiny-reset index=" + lane + " the revisited lane is no longer held");
            }

            // (c) Dropping the history without a revisit discards the pending revisit, so the same packet reports nothing.
            Program.Context = "seed=deterministic step=tiny-reset-dropped count=" + count + " " + mode;
            cache = Held(raw, sparse, false);
            cache.ResetTinyHoleHistory(true);
            cache.ResetTinyHoleHistory(false);
            raw[lane] = 3;
            Scan(cache, raw, true, sparse, true);
            Program.Check(
                cache.ChangedCount == 0 && cache.LastForcedWords == 0,
                "tiny-reset index=" + lane + " ResetTinyHoleHistory(false) drops pending revisits; changed=" + cache.ChangedCount + " forced=" + cache.LastForcedWords);
        }
    }
    // Owned (hidden) lanes already map raw 1 and raw 3 to the same action, so 1<->3 flips stay silent while the cached state keeps tracking.
    internal static void OwnedOutsideFlips()
    {
        Program.Context = "seed=deterministic step=owned-outside count=6";
        var cache = new VisibilityDeltaCache(6);
        for (int i = 0; i < 6; i++)
            cache.Configure(i, 0, true);
        cache.EnableActionFiltering();
        cache.SetOwned(0, true);
        cache.SetOwned(2, true);
        uint[] Pack6(params byte[] states)
        {
            var packed = new uint[4 + 2];
            for (int i = 0; i < states.Length; i++)
                packed[4 + i / 4] |= (uint)states[i] << ((i % 4) * 8);
            return packed;
        }
        bool Emitted(int index, byte previous, byte current)
        {
            for (int c = 0; c < cache.ChangedCount; c++)
                if (cache.ChangedIndices[c] == index)
                    return cache.PreviousStates[c] == previous && cache.CurrentStates[c] == current;
            return false;
        }
        cache.Update(Pack6(3, 3, 3, 3, 3, 3));
        Program.Check(cache.ChangedCount == 6, "first observation reports every eligible lane");
        cache.Update(Pack6(1, 1, 1, 1, 3, 3));
        Program.Check(
            cache.RawChangedCount == 4 && cache.ChangedCount == 2 && Emitted(1, 3, 1) && Emitted(3, 3, 1),
            "owned outside->occluded is silent; unowned lanes still start candidacy");
        Program.Check(cache.GetRawState(0) == 1 && cache.GetRawState(2) == 1, "silent owned flips still advance the cached raw state");
        cache.Update(Pack6(3, 3, 3, 3, 3, 3));
        Program.Check(
            cache.RawChangedCount == 4 && cache.ChangedCount == 2 && Emitted(1, 1, 3) && Emitted(3, 1, 3),
            "owned occluded->outside is silent; unowned candidates are cancelled");
        cache.Update(Pack6(1, 3, 3, 3, 3, 3));
        cache.Update(Pack6(0, 3, 2, 3, 3, 3));
        Program.Check(
            cache.ChangedCount == 2 && Emitted(0, 1, 0) && Emitted(2, 3, 2),
            "owned lanes compare against the latest raw state, so a reveal after filtered flips reports the true previous state");
        cache.SetOwned(0, false);
        cache.SetOwned(2, false);
        cache.Update(Pack6(0, 3, 2, 3, 3, 3));
        Program.Check(cache.ChangedCount == 0, "releasing ownership of a non-outside lane needs no revisit");
        cache.Update(Pack6(0, 3, 3, 3, 3, 3));
        cache.SetOwned(1, true);
        cache.Update(Pack6(0, 3, 3, 3, 3, 3));
        Program.Check(cache.ChangedCount == 1 && Emitted(1, 255, 3), "ownership change while outside forces one revisit");
    }
    // Behind lanes: reason-only transitions inside state 3 reach the consumer for flagged lanes that are unowned or held by a behind hide; a lane owned by
    // an occlusion-proof hide stays silent. Bucket-only changes stay silent, and with tracking off no behind bit or change exists (the state-only baseline).
    internal static void BehindLanes()
    {
        Program.Context = "seed=deterministic step=behind count=8";
        var cache = new VisibilityDeltaCache(8);
        for (int i = 0; i < 8; i++)
            cache.Configure(i, 0, true);
        cache.EnableActionFiltering();
        cache.SetBehindTracking(true);
        for (int i = 0; i < 8; i++)
            cache.SetBehind(i, i < 6);
        // Lane 2 is held by a behind hide, lane 5 by an occlusion-proof hide.
        cache.SetOwned(2, true);
        cache.SetBehindHidden(2, true);
        cache.SetOwned(5, true);
        byte Lane(int reason, int state = 3) => (byte)(state | (reason << 2));
        uint[] Pack8(params byte[] lanes)
        {
            var packed = new uint[4 + 2];
            for (int i = 0; i < lanes.Length; i++)
                packed[4 + i / 4] |= (uint)lanes[i] << ((i % 4) * 8);
            return packed;
        }
        bool Emitted(int index)
        {
            for (int c = 0; c < cache.ChangedCount; c++)
                if (cache.ChangedIndices[c] == index)
                    return cache.PreviousStates[c] == 3 && cache.CurrentStates[c] == 3;
            return false;
        }
        cache.Update(Pack8(Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12)));
        Program.Check(cache.ChangedCount == 8, "first observation reports every eligible lane");
        Program.Check(!cache.IsBehindHold(0) && !cache.IsBehindFar(0), "margin reason is not behind");
        // 0,1 far (bucket 0 and 7), 2 far while behind-hidden, 3 hold, 4 unchanged, 5 far while proof-hidden, 6 far on an unflagged lane, 7 reason 57 (not a behind reason).
        cache.Update(Pack8(Lane(48), Lane(55), Lane(50), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(
            cache.ChangedCount == 4 && Emitted(0) && Emitted(1) && Emitted(2) && Emitted(3),
            "flagged lanes report margin->behind, including a behind-hidden lane that action filtering would keep silent; a proof-hidden lane stays silent");
        Program.Check(cache.IsBehindFar(5), "a silent proof-hidden lane still tracks its behind bits");
        Program.Check(
            cache.IsBehindFar(0) && cache.IsBehindHold(0) && cache.IsBehindFar(1) && cache.IsBehindHold(2) && cache.IsBehindFar(2),
            "far reasons 48..55 set both bits");
        Program.Check(cache.IsBehindHold(3) && !cache.IsBehindFar(3), "reason 56 holds without being queue-eligible");
        Program.Check(!cache.IsBehindHold(4) && !cache.IsBehindHold(7) && cache.IsBehindFar(6), "reason 57 is not behind; unflagged lanes still track the bit without reporting");
        // Bucket-only change (55->49) is silent; far->hold (0) and far->margin on the owned lane (2) report.
        cache.Update(Pack8(Lane(56), Lane(49), Lane(12), Lane(56), Lane(12), Lane(12), Lane(48), Lane(57)));
        Program.Check(
            cache.ChangedCount == 2 && Emitted(0) && Emitted(2) && cache.IsBehindHold(0) && !cache.IsBehindFar(0) && !cache.IsBehindHold(2),
            "far->hold and owned behind->margin report; bucket-only changes and a proof-hidden lane leaving behind are silent");
        // Released while outside, the proof-hidden lane is revisited once with its current behind bits.
        cache.Update(Pack8(Lane(56), Lane(49), Lane(12), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(cache.ChangedCount == 0 && cache.IsBehindFar(5), "proof-hidden lane: margin->behind stays silent");
        cache.SetOwned(5, false);
        cache.Update(Pack8(Lane(56), Lane(49), Lane(12), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(cache.ChangedCount == 1 && cache.ChangedIndices[0] == 5, "releasing a lane while outside forces one revisit, which the consumer observes as behind");
        // A behind hide converted to an ordinary hide stops reporting behind transitions.
        cache.SetBehindHidden(2, false);
        cache.Update(Pack8(Lane(56), Lane(49), Lane(48), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(cache.ChangedCount == 0, "a converted behind hide is silent on margin->behind");
        cache.Update(Pack8(Lane(56), Lane(49), Lane(12), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        // Behind -> in view reports through the ordinary state change as before.
        cache.Update(Pack8(Lane(0, 0), Lane(49), Lane(12), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(cache.ChangedCount == 1 && cache.GetRawState(0) == 0 && !cache.IsBehindHold(0), "leaving the outside state clears both bits");
        // The sparse GPU-mask scan folds the same bits: mark word 0 dirty only.
        var masked = new uint[4 + 2 + 1 + 1];
        masked[4] = Pack8(Lane(48), Lane(49), Lane(12), Lane(56))[4];
        masked[5] = Pack8(0, 0, 0, 0, Lane(12), Lane(48), Lane(48), Lane(57))[5];
        masked[7] = 1u;
        cache.AdvanceGpuRepairs();
        bool sparse = cache.UpdateGpuMask(masked, 4 + 2 + 1, 4);
        Program.Check(sparse && cache.ChangedCount == 1 && cache.ChangedIndices[0] == 0, "GPU-mask scan reports behind transitions of a flagged lane");
        Program.Check(cache.IsBehindFar(0) && cache.IsBehindFar(1), "GPU-mask scan stores the folded bits");
        // Re-flagging a lane forces exactly one revisit; clearing tracking removes every behind bit and report.
        cache.SetBehind(5, false);
        cache.SetBehind(5, true);
        cache.Update(masked);
        Program.Check(cache.ChangedCount == 1 && cache.ChangedIndices[0] == 5, "SetBehind forces a single revisit of the lane");
        cache.SetBehindTracking(false);
        cache.Update(Pack8(Lane(48), Lane(48), Lane(12), Lane(56), Lane(12), Lane(48), Lane(48), Lane(57)));
        Program.Check(cache.ChangedCount == 0 && !cache.IsBehindHold(0) && !cache.IsBehindFar(1), "tracking off: behind reasons are plain state 3 and report nothing");
        var off = new VisibilityDeltaCache(8);
        for (int i = 0; i < 8; i++)
        {
            off.Configure(i, 0, true);
            off.SetBehind(i, true);
        }
        off.EnableActionFiltering();
        off.Update(Pack8(Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12), Lane(12)));
        off.Update(Pack8(Lane(48), Lane(55), Lane(50), Lane(56), Lane(12), Lane(12), Lane(48), Lane(57)));
        Program.Check(off.ChangedCount == 0 && off.RawChangedCount == 0, "a cache that never enabled tracking is byte-identical to the state-only baseline");
    }
    // EvaluateBox visible diagnostics (reasons 19, 23..29) are reason-only differences inside state 0: no changed lane on any filtering mode, and
    // for tiny-hole history they act exactly like reason 0 (a reason-33 claim contradicted by any of them is held visible). Reason 40 (near zone) does not.
    internal static void VisibleReasons()
    {
        Program.Context = "seed=deterministic step=visible-reasons count=8";
        byte Lane(int reason, int state = 0) => (byte)(state | (reason << 2));
        uint[] Pack8(params byte[] lanes)
        {
            var packed = new uint[4 + 2];
            for (int i = 0; i < lanes.Length; i++)
                packed[4 + i / 4] |= (uint)lanes[i] << ((i % 4) * 8);
            return packed;
        }
        int[] visible = { 0, 19, 23, 24, 25, 26, 27, 28, 29 };
        foreach (bool tiny in new[] { false, true })
            foreach (bool actions in new[] { false, true })
            {
                var cache = new VisibilityDeltaCache(8);
                for (int i = 0; i < 8; i++)
                    cache.Configure(i, 0, true);
                if (actions)
                    cache.EnableActionFiltering();
                if (tiny)
                    cache.SetTinyHoleFiltering(true);
                for (int step = 0; step < visible.Length; step++)
                {
                    var lanes = new byte[8];
                    for (int i = 0; i < 8; i++)
                        lanes[i] = Lane(visible[(i + step) % visible.Length]);
                    cache.Update(Pack8(lanes));
                    if (step == 0)
                        continue;
                    Program.Check(
                        cache.ChangedCount == 0 && cache.RawChangedCount == 0,
                        "reason-only visible changes report nothing tiny=" + tiny + " actions=" + actions + " step=" + step);
                }
            }
        foreach (int reason in new[] { 0, 19, 23, 24, 25, 26, 27, 28, 29, 40 })
        {
            var cache = new VisibilityDeltaCache(8);
            for (int i = 0; i < 8; i++)
                cache.Configure(i, 0, true);
            cache.SetTinyHoleFiltering(true);
            cache.Update(Pack8(Lane(33, 1)));
            cache.Update(Pack8(Lane(reason)));
            cache.Update(Pack8(Lane(33, 1)));
            bool contradicted = reason != 40;
            Program.Check(
                cache.GetRawState(0) == (contradicted ? 0 : 1),
                "tiny-hole claim after visible reason " + reason + " expected state " + (contradicted ? 0 : 1) + " observed " + cache.GetRawState(0));
        }
    }
    private static void Throws<T>(Action action, string message = null) where T : Exception
    {
        try
        {
            action();
        }
        catch (T error)
        {
            Program.Check(message == null || error.Message == message, "index=none exception message " + error.Message);
            return;
        }
        throw new InvalidOperationException(Program.Context + " index=none expected " + typeof(T).Name);
    }
    internal static void Bounds()
    {
        Program.Context = "seed=deterministic step=bounds count=129";
        var cache = new VisibilityDeltaCache(129);
        Throws<ArgumentNullException>(() => cache.Update(null));
        Throws<ArgumentException>(() => cache.Update(new uint[4]));
        var tail = new uint[40];
        tail[39] = 2;
        Throws<ArgumentException>(() => cache.UpdateGpuMask(tail, 38), "GPU mask exceeds packed capacity");
    }
}
