using System;

// Decides when a device rescan may start. Requests that arrive close together merge into one scan, a request
// that arrives while a scan runs schedules exactly one more, and a steady stream of requests cannot postpone the
// scan forever. Times are milliseconds on a monotonic clock. Use it from a single thread.
internal sealed class ScanGate
{
    readonly long quiet, longest;
    bool pending, running;
    long firstRequest, due;

    public ScanGate(long quietMs, long longestWaitMs)
    {
        if (quietMs < 0) throw new ArgumentOutOfRangeException("quietMs");
        if (longestWaitMs < quietMs) throw new ArgumentOutOfRangeException("longestWaitMs");
        quiet = quietMs; longest = longestWaitMs;
    }
    public bool Pending { get { return pending; } }
    public bool Running { get { return running; } }

    public void Request(long now) { Request(now,quiet); }
    public void Request(long now,long settleMs)
    {
        if (settleMs<0 || settleMs>longest) throw new ArgumentOutOfRangeException("settleMs");
        if (!pending) { pending=true; firstRequest=now; due=now; }
        due=Math.Min(firstRequest+longest,Math.Max(due,now+settleMs));
    }
    // True when a scan should start now. The caller must call End when that scan finishes.
    public bool TryBegin(long now)
    {
        if (running || !pending) return false;
        if (now < due) return false;
        pending = false; running = true;
        return true;
    }
    // A scheduled refresh is immediately due unless an endpoint burst is already settling.
    public void Refresh(long now)
    {
        if (pending) return;
        Request(now,0);
    }
    public int Delay(long now)
    {
        long wait=pending ? due-now : quiet;
        return (int)Math.Max(1,Math.Min(Int32.MaxValue,wait));
    }
    public void End() { running = false; }
}

// A device can be announced before its render/capture profiles become active, with
// no final callback. Keep these full reads independent of the debounce gate and of
// any number of intervening incremental default/metadata updates.
internal sealed class DiscoverySchedule
{
    const long Never = Int64.MaxValue;
    const int FirstRetry = 350;
    long watchdog, topology = Never, early = Never, late = Never, retry = Never;
    long lastChange, followUp;
    int backoff = FirstRetry;

    internal long Due
    {
        get { return Math.Min(watchdog, Math.Min(Math.Min(topology,retry), Math.Min(early,late))); }
    }

    internal void Notify(long now, ScanReason reason)
    {
        if ((reason & (ScanReason.Added | ScanReason.Removed | ScanReason.State)) != 0)
        {
            topology = now;
            // This event itself forces a new full read. Anchor the
            // follow-up to it, not to an obsolete plug/unplug cycle.
            early = followUp = now+750;
            late = now+2500;
        }
        else if ((reason & ScanReason.Property) != 0)
        {
            // Some drivers report a newly connected analog jack only as a property update.
            followUp = now+1100;
        }
        else return;
        lastChange = now;
        early = Math.Min(early,followUp);
    }

    internal void Complete(long startedAt,long now,bool full,bool reliable,bool registered)
    {
        int interval = registered ? 10000 : 2500;
        if (full)
        {
            // A slow scan may finish after another notification or deadline. Only
            // consume deadlines the snapshot was actually new enough to cover.
            if (topology <= startedAt) topology = Never;
            if (early <= startedAt) early = lastChange > startedAt ? followUp : Never;
            if (late <= startedAt) late = Never;
            watchdog = now+interval;
            retry = Never;
            if (reliable) backoff = FirstRetry;
        }
        if (!reliable)
        {
            retry = Math.Min(retry, now+Math.Min(backoff,interval));
            if (full) backoff = Math.Min(backoff*2,interval);
        }
    }
}
