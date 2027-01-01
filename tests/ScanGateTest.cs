using System;

// Offline cases for ScanGate. Time is passed in by hand, so nothing sleeps.
public static class ScanGateTest
{
    static int assertions;
    static void Check(bool result, string scenario)
    {
        if (!result) throw new Exception("Failed: " + scenario);
        Console.WriteLine("PASS " + scenario);
        assertions++;
    }
    static bool Throws<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return true; }
        return false;
    }
    static void Reconciliation()
    {
        var schedule = new DiscoverySchedule();
        Check(schedule.Due == 0, "the first pass always takes a complete inventory");
        schedule.Complete(0,100,true,true,true);
        Check(schedule.Due == 10100, "a registered listener still has an independent watchdog");
        for (int t=200;t<10000;t+=100) {
            schedule.Notify(t,ScanReason.Default);
            schedule.Complete(t,t+40,false,true,true);
        }
        Check(schedule.Due == 10100, "continuous default changes cannot push back full reconciliation");
        schedule.Notify(10000,ScanReason.State | ScanReason.Property);
        Check(schedule.Due == 10000, "topology events require a full scan after the gate settles");
        schedule.Complete(10180,10230,true,true,true);
        long first = schedule.Due;
        Check(first>10230 && first<=11000,"activation is rechecked even without a final callback");
        schedule.Complete(first-1,first+20,true,true,true);
        Check(schedule.Due == first,"a snapshot started too early cannot consume the delayed check");
        schedule.Complete(first+21,first+50,true,true,true);
        long last = schedule.Due;
        Check(last>first+500 && last<=13000,"late stereo, capture or HDMI profiles get a second check");
        schedule.Complete(last,last+60,true,true,true);
        Check(schedule.Due == last+10060,"a settled burst leaves no recurring fast polling");

        schedule.Notify(20000,ScanReason.Added);
        schedule.Notify(20210,ScanReason.Removed);
        schedule.Complete(20180,20260,true,true,true);
        Check(schedule.Due<=20260,"an event during enumeration still requires a fresh inventory");
        schedule.Complete(20400,20440,true,true,true);
        Check(schedule.Due>20440 && schedule.Due<=21210,"a new burst preserves a short follow-up");

        schedule = new DiscoverySchedule();
        schedule.Complete(0,30,true,true,true);
        schedule.Notify(100,ScanReason.Added);
        schedule.Complete(280,340,true,true,true);
        schedule.Notify(660,ScanReason.Removed);
        schedule.Complete(840,900,true,true,true);
        Check(schedule.Due==1410,"a fresh full removal cancels the superseded insertion follow-up");
        schedule = new DiscoverySchedule();
        schedule.Complete(0,30,true,true,true);
        schedule.Notify(100,ScanReason.Property);
        Check(schedule.Due==1200,"property-only drivers schedule one delayed inventory");
        schedule.Notify(1250,ScanReason.Property);
        schedule.Complete(1200,1400,true,true,true);
        Check(schedule.Due==2350,"a property arriving inside its predecessor's rescan keeps a delayed check");
        schedule.Complete(2350,2400,true,true,true);
        Check(schedule.Due==12400,"the second property recheck settles without a loop");
        schedule.Notify(3000,ScanReason.State);
        schedule.Complete(3180,6900,true,false,true);
        Check(schedule.Due<=6900,"a long failed snapshot cannot consume later hardware checks");
        schedule.Complete(6900,6940,true,true,true);
        Check(schedule.Due==16940,"one fresh pass covers both overdue deadlines and cancels retry");

        schedule = new DiscoverySchedule();
        schedule.Complete(0,20,true,false,true);
        Check(schedule.Due>20 && schedule.Due<1020,"a failed cold read retries soon without spinning");
        long retry=schedule.Due;
        schedule.Complete(30,60,false,true,true);
        Check(schedule.Due==retry,"a successful incremental read cannot clear an unresolved error");
        long previous=retry-20;
        for (int i=0;i<12;i++) {
            long start=schedule.Due;
            schedule.Complete(start,start+20,true,false,true);
            long delay=schedule.Due-(start+20);
            if (delay<previous || delay>10000) throw new Exception("unbounded retry/backoff");
            previous=delay;
        }
        Check(previous==10000,"persistent failures back off to the normal reconciliation interval");
        long success=schedule.Due;
        schedule.Complete(success,success+20,true,true,false);
        Check(schedule.Due==success+2520,"unregistered notifications retain a fast fallback poll");
        schedule.Complete(success+100,success+120,false,false,false);
        Check(schedule.Due<success+1120,"a complete recovery resets the retry budget");
    }
    public static int Main()
    {
        Reconciliation();
        var idle = new ScanGate(400, 2000);
        Check(!idle.TryBegin(0) && !idle.TryBegin(10000), "nothing starts without a request");

        Check(idle.Delay(10000)==400 && new ScanGate(0,0).Delay(0)==1 &&
            new ScanGate(Int64.MaxValue,Int64.MaxValue).Delay(0)==Int32.MaxValue,"idle delay fits the timer interval");

        var g = new ScanGate(400, 2000);
        g.Request(0);
        Check(!g.TryBegin(399), "a scan waits for the quiet period");
        Check(g.TryBegin(400) && g.Running && !g.Pending, "a scan starts once the quiet period has passed");
        Check(!g.TryBegin(1000), "no second scan starts while one runs");
        g.End();
        Check(!g.TryBegin(2000) && !g.Running, "finishing a scan leaves nothing to do");

        g = new ScanGate(400, 2000);
        g.Request(0); g.Request(100); g.Request(200);
        Check(!g.TryBegin(500) && g.TryBegin(600), "a burst of requests becomes one scan");
        g.End();
        Check(!g.TryBegin(5000), "the burst leaves no extra scan behind");

        g = new ScanGate(400, 2000);
        g.Request(0);
        g.TryBegin(400);
        g.Request(450);
        Check(g.Pending && !g.TryBegin(2000), "a request during a scan waits for it to finish");
        g.End();
        Check(g.TryBegin(2000) && !g.Pending, "a request during a scan schedules exactly one more");
        g.End();
        Check(!g.TryBegin(9000), "the follow-up scan leaves nothing pending");

        g = new ScanGate(400, 2000);
        long began = -1;
        for (long t = 0; t <= 4000 && began < 0; t += 100)
        {
            g.Request(t);
            if (g.TryBegin(t)) began = t;
        }
        Check(began == 2000, "a steady stream of requests cannot postpone the scan forever");

        g = new ScanGate(400, 2000);
        g.End();
        g.Request(0);
        Check(g.TryBegin(400), "ending without a scan is harmless");
        g.End();
        g.Request(5000);
        Check(!g.TryBegin(5100) && g.TryBegin(5400), "each request opens a fresh quiet window");

        g = new ScanGate(400,2000);
        g.Refresh(10000);
        Check(g.TryBegin(10000), "a due fallback poll starts immediately");
        g.Request(10100);
        g.Refresh(10150);
        g.End();
        Check(!g.TryBegin(10499) && g.TryBegin(10500), "a poll or open panel never steals or extends a hardware burst");
        g.End();
        Check(!g.Pending && !g.TryBegin(20000), "a consumed poll creates no extra scan");

        g=new ScanGate(180,850);
        g.Request(100,240); g.Request(110,100); g.Refresh(120);
        Check(g.Delay(130)==210 && !g.TryBegin(339) && g.TryBegin(340),"short default events cannot shorten an unfinished property burst");
        g.End(); g.Request(400,180); g.Request(1200,240);
        Check(g.TryBegin(1250),"mixed bursts have an absolute ceiling");
        var eager = new ScanGate(0, 0);
        eager.Request(10);
        Check(eager.TryBegin(10), "a zero quiet period starts at once");

        Check(Throws<ArgumentOutOfRangeException>(() => new ScanGate(-1, 10)), "a negative quiet period is rejected");
        Check(Throws<ArgumentOutOfRangeException>(() => new ScanGate(500, 100)), "a longest wait below the quiet period is rejected");

        Console.WriteLine(assertions + " scan gate checks passed.");
        return 0;
    }
}
