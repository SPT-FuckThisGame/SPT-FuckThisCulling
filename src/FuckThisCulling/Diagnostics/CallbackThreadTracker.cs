using System.Text;
using System.Threading;

namespace FuckThisCulling.Diagnostics;

/// <summary>
/// Which threads delivered engine callbacks during one <see cref="RuntimeMetrics"/> capture: the last callback thread since the
/// preceding sample and the bounded set of distinct callback threads seen. Callbacks may arrive on any thread, so all state is updated atomically.
/// </summary>
internal sealed class CallbackThreadTracker
{
    private readonly int[] _identities = new int[16];
    private int _last = -1;

    /// <summary>
    /// Notes a callback on the current thread. Returns whether it is <paramref name="mainThread"/>; any other thread counts a ThreadMismatch.
    /// </summary>
    internal bool Observe(CounterLedger counters, int mainThread)
    {
        int id = Thread.CurrentThread.ManagedThreadId;
        Interlocked.Exchange(ref _last, id);
        bool retained = false;
        for (int i = 0; i < _identities.Length; i++)
        {
            int previousId = Interlocked.CompareExchange(ref _identities[i], id, 0);
            if (previousId == 0 || previousId == id)
            {
                retained = true;
                break;
            }
        }
        if (!retained)
            counters.Add(RuntimeMetrics.Counter.CallbackThreadIdentityDrops, 1);
        if (id != mainThread)
            counters.Add(RuntimeMetrics.Counter.ThreadMismatch, 1);
        return id == mainThread;
    }

    /// <summary>Returns the last callback thread since the preceding take (-1 for none) and clears it.</summary>
    internal int TakeLast() => Interlocked.Exchange(ref _last, -1);

    /// <summary>Appends one provenance line per distinct callback thread seen.</summary>
    internal void AppendSeen(StringBuilder text)
    {
        for (int i = 0; i < _identities.Length; i++)
        {
            int id = Volatile.Read(ref _identities[i]);
            if (id != 0)
                text.AppendLine("callbackThreadSeen=" + id);
        }
    }
}
