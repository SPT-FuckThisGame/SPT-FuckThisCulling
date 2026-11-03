using System;
using System.Collections.Generic;
using FuckThisCulling.Engine;

namespace FuckThisCulling.UnitTests;

internal static class SlotCollectionsTests
{
    private const int Operations = 10000;
    private const int InitialCapacity = 48;
    private const int GrownCapacity = 96;
    private const int GrowStep = 5000;

    internal static void DenseSet()
    {
        Program.Context = "seed=deterministic step=dense-set-order count=4";
        var ordered = new DenseSlotSet(16);
        foreach (int slot in new[] { 5, 3, 9, 1 })
            Program.Check(ordered.Add(slot), "DenseSlotSet first add of " + slot + " must report true");
        ExpectOrder(ordered, new[] { 5, 3, 9, 1 }, "append order");
        Program.Check(ordered.Remove(5), "DenseSlotSet remove of head member must report true");
        ExpectOrder(ordered, new[] { 1, 3, 9 }, "tail moves into the removed first position");
        Program.Check(ordered.Remove(3), "DenseSlotSet remove of middle member must report true");
        ExpectOrder(ordered, new[] { 1, 9 }, "tail moves into the removed middle position");
        Program.Check(ordered.Remove(9), "DenseSlotSet remove of tail member must report true");
        ExpectOrder(ordered, new[] { 1 }, "tail removal leaves the prefix");
        Program.Check(ordered.Add(9) && ordered.Add(5), "DenseSlotSet re-add after removal must report true");
        ExpectOrder(ordered, new[] { 1, 9, 5 }, "re-add appends");

        Program.Context = "seed=deterministic step=dense-set-noops count=16";
        var set = new DenseSlotSet(16);
        Program.Check(set.Add(7), "DenseSlotSet add of absent slot must report true");
        Program.Check(!set.Add(7), "DenseSlotSet double add must be a no-op returning false");
        Program.Check(set.Count == 1 && set.At(0) == 7, "DenseSlotSet double add must not duplicate");
        Program.Check(set.Remove(7), "DenseSlotSet remove of present slot must report true");
        Program.Check(!set.Remove(7), "DenseSlotSet double remove must be a no-op returning false");
        Program.Check(!set.Remove(3), "DenseSlotSet remove of never-added slot must report false");
        Program.Check(set.Count == 0 && !set.Contains(7) && !set.Contains(3), "DenseSlotSet no-ops must leave the set empty");
        Program.Check(!set.Contains(-1) && !set.Contains(16) && !set.Remove(-1) && !set.Remove(16), "DenseSlotSet out-of-range slots must be absent");

        Program.Context = "seed=deterministic step=dense-set-reverse-removal count=32";
        var reverse = new DenseSlotSet(32);
        var reverseReference = new List<int>();
        for (int slot = 0; slot < 32; slot++)
        {
            reverse.Add(slot);
            reverseReference.Add(slot);
        }
        for (int i = reverse.Count - 1; i >= 0; i--)
        {
            int slot = reverse.At(i);
            Program.Check(slot == reverseReference[i], "DenseSlotSet reverse iteration slot at " + i);
            if (slot % 3 == 0 || slot % 7 == 0)
            {
                reverse.Remove(slot);
                RemoveReference(reverseReference, slot);
            }
        }
        ExpectEqual(reverse, reverseReference, "reverse iteration removal");

        Program.Context = "seed=deterministic step=dense-set-pop-all count=32";
        while (reverse.Count > 0)
        {
            int tail = reverse.At(reverse.Count - 1);
            Program.Check(tail == reverseReference[reverseReference.Count - 1], "DenseSlotSet tail pop slot");
            reverse.Remove(tail);
            reverseReference.RemoveAt(reverseReference.Count - 1);
        }
        Program.Check(reverse.Count == 0, "DenseSlotSet pop-all must empty the set");

        Program.Context = "seed=deterministic step=dense-set-clear count=8";
        var cleared = new DenseSlotSet(8);
        for (int slot = 0; slot < 8; slot++)
            cleared.Add(slot);
        cleared.Clear();
        Program.Check(cleared.Count == 0, "DenseSlotSet clear must empty the set");
        for (int slot = 0; slot < 8; slot++)
            Program.Check(!cleared.Contains(slot), "DenseSlotSet clear must drop membership of " + slot);
        Program.Check(cleared.Add(4) && cleared.Add(2), "DenseSlotSet add after clear must report true");
        ExpectOrder(cleared, new[] { 4, 2 }, "add after clear");

        DenseSetRandomized();
    }

    private static void DenseSetRandomized()
    {
        const int seed = 20260211;
        var random = new Random(seed);
        var set = new DenseSlotSet(InitialCapacity);
        var reference = new List<int>();
        int capacity = InitialCapacity;
        for (int step = 0; step < Operations; step++)
        {
            Program.Context = $"seed={seed} step={step} count={capacity}";
            if (step == GrowStep)
            {
                set.EnsureCapacity(GrownCapacity);
                set.EnsureCapacity(InitialCapacity);
                capacity = GrownCapacity;
                ExpectEqual(set, reference, "growth keeps membership and order");
            }
            int slot = random.Next(capacity);
            int op = random.Next(100);
            if (op < 40)
            {
                bool expected = !reference.Contains(slot);
                if (expected)
                    reference.Add(slot);
                Program.Check(set.Add(slot) == expected, "DenseSlotSet add result for " + slot);
            }
            else if (op < 80)
            {
                bool expected = RemoveReference(reference, slot);
                Program.Check(set.Remove(slot) == expected, "DenseSlotSet remove result for " + slot);
            }
            else if (op < 99)
            {
                Program.Check(set.Contains(slot) == reference.Contains(slot), "DenseSlotSet contains result for " + slot);
            }
            else
            {
                set.Clear();
                reference.Clear();
            }
            ExpectEqual(set, reference, "random operation");
            if (step % 100 == 0)
            {
                for (int probe = 0; probe < capacity; probe++)
                    Program.Check(set.Contains(probe) == reference.Contains(probe), "DenseSlotSet membership of " + probe);
            }
        }
    }

    internal static void Fifo()
    {
        Program.Context = "seed=deterministic step=fifo-order count=4";
        var queue = new SlotFifo(16);
        Program.Check(queue.Count == 0 && queue.Head == -1, "SlotFifo must start empty with Head -1");
        Program.Check(!queue.TryDequeue(out int none) && none == -1, "SlotFifo dequeue of an empty queue must fail with -1");
        foreach (int slot in new[] { 5, 3, 9, 1 })
            Program.Check(queue.Enqueue(slot), "SlotFifo first enqueue of " + slot + " must report true");
        Program.Check(queue.Count == 4 && queue.Head == 5, "SlotFifo head must be the oldest slot");
        ExpectDrain(queue, new[] { 5, 3, 9, 1 }, "enqueue order");
        Program.Check(queue.Count == 0 && queue.Head == -1, "SlotFifo drain must empty the queue");

        Program.Context = "seed=deterministic step=fifo-middle-removal count=10";
        var middle = new SlotFifo(10);
        for (int slot = 0; slot < 10; slot++)
            middle.Enqueue(slot);
        Program.Check(middle.Remove(4), "SlotFifo middle removal must report true");
        Program.Check(middle.Remove(0) && middle.Head == 1, "SlotFifo head removal must advance Head");
        Program.Check(middle.Remove(9), "SlotFifo tail removal must report true");
        Program.Check(middle.Enqueue(9) && middle.Remove(5), "SlotFifo re-enqueue after tail removal must append");
        Program.Check(middle.Count == 7 && !middle.Contains(4) && !middle.Contains(0) && !middle.Contains(5) && middle.Contains(9), "SlotFifo membership after removals");
        ExpectDrain(middle, new[] { 1, 2, 3, 6, 7, 8, 9 }, "order after middle, head and tail removals");

        Program.Context = "seed=deterministic step=fifo-single count=4";
        var single = new SlotFifo(4);
        Program.Check(single.Enqueue(2) && single.Contains(2) && single.Head == 2, "SlotFifo single member must be the head and a member");
        Program.Check(!single.Enqueue(2) && single.Count == 1, "SlotFifo double enqueue of the only member must be a no-op");
        Program.Check(single.Remove(2) && !single.Contains(2) && single.Head == -1 && single.Count == 0, "SlotFifo removing the only member must empty the queue");
        Program.Check(single.Enqueue(2) && single.Enqueue(1) && single.Head == 2, "SlotFifo re-enqueue after emptying must restart at the head");

        Program.Context = "seed=deterministic step=fifo-noops count=16";
        var noops = new SlotFifo(16);
        noops.Enqueue(7);
        noops.Enqueue(8);
        Program.Check(!noops.Enqueue(7) && !noops.Enqueue(8), "SlotFifo double enqueue must be a no-op returning false");
        Program.Check(noops.Count == 2, "SlotFifo double enqueue must not duplicate");
        Program.Check(noops.Remove(8) && !noops.Remove(8), "SlotFifo double remove must be a no-op returning false");
        Program.Check(!noops.Remove(3), "SlotFifo remove of never-enqueued slot must report false");
        Program.Check(!noops.Contains(-1) && !noops.Contains(16) && !noops.Remove(-1) && !noops.Remove(16), "SlotFifo out-of-range slots must be absent");
        ExpectDrain(noops, new[] { 7 }, "no-ops keep order");

        Program.Context = "seed=deterministic step=fifo-clear count=8";
        var cleared = new SlotFifo(8);
        for (int slot = 0; slot < 8; slot++)
            cleared.Enqueue(slot);
        cleared.Clear();
        Program.Check(cleared.Count == 0 && cleared.Head == -1, "SlotFifo clear must empty the queue");
        for (int slot = 0; slot < 8; slot++)
            Program.Check(!cleared.Contains(slot), "SlotFifo clear must drop membership of " + slot);
        Program.Check(cleared.Enqueue(6) && cleared.Enqueue(2), "SlotFifo enqueue after clear must report true");
        ExpectDrain(cleared, new[] { 6, 2 }, "enqueue after clear");

        FifoRandomized();
    }

    private static void FifoRandomized()
    {
        const int seed = 20260212;
        var random = new Random(seed);
        var queue = new SlotFifo(InitialCapacity);
        var reference = new LinkedList<int>();
        int capacity = InitialCapacity;
        for (int step = 0; step < Operations; step++)
        {
            Program.Context = $"seed={seed} step={step} count={capacity}";
            if (step == GrowStep)
            {
                queue.EnsureCapacity(GrownCapacity);
                queue.EnsureCapacity(InitialCapacity);
                capacity = GrownCapacity;
                RebuildAndCompare(queue, reference, "growth keeps membership and order");
            }
            int slot = random.Next(capacity);
            int op = random.Next(100);
            if (op < 35)
            {
                bool expected = !reference.Contains(slot);
                if (expected)
                    reference.AddLast(slot);
                Program.Check(queue.Enqueue(slot) == expected, "SlotFifo enqueue result for " + slot);
            }
            else if (op < 65)
            {
                Program.Check(queue.Remove(slot) == reference.Remove(slot), "SlotFifo remove result for " + slot);
            }
            else if (op < 85)
            {
                bool expected = reference.First != null;
                int expectedSlot = expected ? reference.First.Value : -1;
                if (expected)
                    reference.RemoveFirst();
                Program.Check(queue.TryDequeue(out int dequeued) == expected, "SlotFifo dequeue result");
                Program.Check(dequeued == expectedSlot, "SlotFifo dequeued slot " + dequeued + " expected " + expectedSlot);
            }
            else if (op < 99)
            {
                Program.Check(queue.Contains(slot) == reference.Contains(slot), "SlotFifo contains result for " + slot);
            }
            else
            {
                queue.Clear();
                reference.Clear();
            }
            Program.Check(queue.Count == reference.Count, "SlotFifo count " + queue.Count + " expected " + reference.Count);
            Program.Check(queue.Head == (reference.First != null ? reference.First.Value : -1), "SlotFifo head after random operation");
            if (step % 250 == 0)
                RebuildAndCompare(queue, reference, "periodic order check");
        }
        RebuildAndCompare(queue, reference, "final order check");
        for (int probe = 0; probe < capacity; probe++)
            Program.Check(queue.Contains(probe) == reference.Contains(probe), "SlotFifo membership of " + probe);
    }

    // The FIFO has no iterator, so drain it against the reference and enqueue the same order back; the rebuilt links must still behave identically.
    private static void RebuildAndCompare(SlotFifo queue, LinkedList<int> reference, string what)
    {
        var drained = new List<int>(reference.Count);
        while (queue.TryDequeue(out int slot))
            drained.Add(slot);
        Program.Check(drained.Count == reference.Count, "SlotFifo " + what + " drained " + drained.Count + " expected " + reference.Count);
        int position = 0;
        foreach (int expected in reference)
        {
            Program.Check(drained[position] == expected, "SlotFifo " + what + " position " + position + " slot " + drained[position] + " expected " + expected);
            position++;
        }
        foreach (int slot in drained)
            Program.Check(queue.Enqueue(slot), "SlotFifo " + what + " re-enqueue of " + slot);
    }

    private static bool RemoveReference(List<int> reference, int slot)
    {
        int index = reference.IndexOf(slot);
        if (index < 0)
            return false;
        // The hand-written pattern this set replaces: move the tail into the hole, then RemoveAt(last).
        int last = reference.Count - 1;
        reference[index] = reference[last];
        reference.RemoveAt(last);
        return true;
    }

    private static void ExpectEqual(DenseSlotSet set, List<int> reference, string what)
    {
        Program.Check(set.Count == reference.Count, "DenseSlotSet " + what + " count " + set.Count + " expected " + reference.Count);
        for (int i = 0; i < reference.Count; i++)
            Program.Check(set.At(i) == reference[i], "DenseSlotSet " + what + " position " + i + " slot " + set.At(i) + " expected " + reference[i]);
    }

    private static void ExpectOrder(DenseSlotSet set, int[] expected, string what) =>
        ExpectEqual(set, new List<int>(expected), what);

    private static void ExpectDrain(SlotFifo queue, int[] expected, string what)
    {
        foreach (int slot in expected)
        {
            Program.Check(queue.TryDequeue(out int dequeued), "SlotFifo " + what + " dequeue must succeed");
            Program.Check(dequeued == slot, "SlotFifo " + what + " dequeued " + dequeued + " expected " + slot);
            Program.Check(!queue.Contains(slot), "SlotFifo " + what + " dequeued slot " + slot + " must leave the queue");
        }
        Program.Check(queue.Count == 0 && queue.Head == -1, "SlotFifo " + what + " must end empty");
    }
}
