using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

// Synthetic role stores only. No endpoint, volume or Windows policy writes.
internal static class RouteReliabilityTest
{
    static readonly string[] Next = { "usb", "usb", "usb" };
    static readonly string[] Previous = { "speakers", "speakers", "headset" };
    static int passed, failed;
    static string[] Copy(string[] a) { return (string[])a.Clone(); }

    static void Check(bool ok, string label)
    {
        if (!ok) throw new Exception(label);
    }
    static void Run(string name, Action test)
    {
        try { test(); passed++; }
        catch (Exception e) { failed++; Console.WriteLine("FAIL " + name + " - " + e.Message); }
    }

    static void Coupled(int last)
    {
        var roles = Copy(Previous);
        var writes = new List<int>();
        var before = RouteTransaction.Apply(Next, r => roles[r], (r,id) => {
            writes.Add(r);
            roles[r] = id;
            if (r == 0)
                for (int i = 1; i <= last; i++) roles[i] = id.ToUpperInvariant();
        }, Previous);
        Check(before.SequenceEqual(Previous), "lost the original roles");
        Check(roles.SequenceEqual(Next, StringComparer.OrdinalIgnoreCase), "incomplete route");
        Check(writes.SequenceEqual(last == 1 ? new[] { 0, 2 } : new[] { 0 }), "rewrote a converged role");
    }

    static void Delayed()
    {
        var roles = Copy(Previous);
        var lag = new int[3];
        int writes = 0, completed = 0;
        RouteTransaction.Apply(Next, r => lag[r]-- > 0 ? Previous[r] : roles[r], (r,id) => {
            writes++;
            roles[r] = id;
            lag[r] = 2;
        }, Previous, () => {
            completed++;
            Check(lag[2] == 2, "write timing must precede final verification");
        });
        Check(writes == 3 && completed == 1 && roles.SequenceEqual(Next), "duplicate or missing writes");
    }

    static void Timeout()
    {
        var roles = Copy(Previous);
        var writes = new List<int>();
        int polls = 0;
        string error = null;
        try {
            RouteTransaction.Apply(Next, r => {
                if (r == 2 && writes.Count == 3) polls++;
                return roles[r];
            }, (r,id) => {
                writes.Add(r);
                if (r != 2) roles[r] = id;
            }, Previous);
        } catch (InvalidOperationException e) { error = e.Message; }
        Check(error != null && error.Contains("通话"), "missing role in timeout message");
        Check(polls >= 2 && polls <= 12, "unbounded retry or no grace period");
        Check(writes.Count == 5 && writes.Count(r => r == 2) == 1 && roles.SequenceEqual(Previous), "retry wrote again");
    }

    static void ConflictAfterObservation()
    {
        var roles = Copy(Previous);
        int revertedReads = 0;
        bool refused = false;
        try {
            RouteTransaction.Apply(Next, r => {
                if (r == 0 && roles[1] == "usb" && revertedReads++ == 0) return Previous[r];
                return roles[r];
            }, (r,id) => roles[r] = id, Previous);
        } catch (InvalidOperationException) { refused = true; }
        Check(refused && roles.SequenceEqual(Previous), "a confirmed role that changed back was treated as a late write");
    }

    static void External()
    {
        var roles = Copy(Previous);
        var writes = new List<int>();
        bool refused = false;
        try {
            RouteTransaction.Apply(Next, r => roles[r], (r,id) => {
                writes.Add(r);
                roles[r] = id;
                if (r == 0 && id == "usb") roles[1] = "external";
            }, Previous);
        } catch (InvalidOperationException) { refused = true; }
        Check(refused && writes.SequenceEqual(new[] { 0, 0 }) &&
            roles.SequenceEqual(new[] { "speakers", "external", "headset" }), "external route overwritten");
    }

    static void CoupledRollback()
    {
        var roles = Copy(Previous);
        bool failedWrite = false;
        try {
            RouteTransaction.Apply(Next, r => roles[r], (r,id) => {
                roles[r] = id;
                if (r == 0) roles[1] = id;
                if (r == 2 && id == "usb") throw new IOException("committed but reported failure");
            }, Previous);
        } catch (IOException) { failedWrite = true; }
        Check(failedWrite && roles.SequenceEqual(Previous), "partial commit was not recovered");
    }

    static void ConcurrentChoice()
    {
        var roles = Copy(Previous);
        bool refused = false;
        try {
            RouteTransaction.Apply(new[] { "usb", "usb", "calls" }, r => roles[r], (r,id) => roles[r] = id,
                Previous, null, () => {
                    // Another program selects an endpoint that DeskAudio also
                    // used, but for a different, already confirmed role.
                    roles[0] = "calls";
                    throw new IOException("endpoint disconnected");
                });
        } catch (IOException) { refused = true; }
        Check(refused && roles.SequenceEqual(new[] { "calls", "speakers", "headset" }),
            "the last written endpoint was mistaken for an unconfirmed linked change");
    }

    static void KeepCalls(bool stolen)
    {
        var roles = Copy(Previous);
        var targets = new[] { "usb", "usb", "headset" };
        var writes = new List<int>();
        bool refused = false;
        Action<int,string> write = (r,id) => {
            writes.Add(r);
            roles[r] = id;
            if (r == 0) roles[1] = roles[2] = id;
            if (r == 0 && id == "usb" && stolen) roles[2] = "external";
        };
        try { RouteTransaction.Apply(targets, r => roles[r], write, Previous); }
        catch (InvalidOperationException) { refused = true; }
        if (stolen) {
            Check(refused && roles.SequenceEqual(new[] { "speakers", "speakers", "external" }),
                "compensation lost an intervening call selection");
        } else {
            Check(!refused && roles.SequenceEqual(targets) && writes.SequenceEqual(new[] { 0, 2 }),
                "failed to keep the independent call role");
            RouteTransaction.Apply(Previous, r => roles[r], write, targets);
            Check(roles.SequenceEqual(Previous), "mixed-role undo");
        }
    }

    static void KeepLateCalls(bool external)
    {
        var targets=new[] { "usb","usb","headset" };
        var roles=Copy(Previous);
        bool delayed=false,refused=false;
        var writes=new List<int>();
        try {
            RouteTransaction.Apply(targets,r=>{
                if (r==2 && delayed) { delayed=false; return Previous[2]; }
                return roles[r];
            },(r,id)=>{
                writes.Add(r);
                roles[r]=id;
                if (r==0) {
                    roles[1]=roles[2]=id;
                    if (id=="usb") { delayed=true; if (external) roles[2]="external"; }
                }
            },Previous);
        } catch (InvalidOperationException) { refused=true; }
        Check(external ? refused && roles.SequenceEqual(new[]{"speakers","speakers","external"}) :
            !refused && roles.SequenceEqual(targets) && writes.SequenceEqual(new[]{0,2}),
            "delayed linked update or concurrent call selection");
    }

    static void BusyRead()
    {
        var roles = Copy(Previous);
        int writes = 0;
        bool busy = true;
        RouteTransaction.Apply(Next, r => {
            if (busy && writes == 1) {
                busy = false;
                throw new COMException("busy", unchecked((int)0x8001010A));
            }
            return roles[r];
        }, (r,id) => { roles[r] = id; writes++; }, Previous);
        Check(!busy && writes == 3 && roles.SequenceEqual(Next), "RPC read retry reissued a write");
    }

    static void LateFailure()
    {
        var roles = Copy(Previous);
        bool late = false, failedWrite = false;
        try {
            RouteTransaction.Apply(Next, r => {
                if (late && r == 0) { late = false; return Previous[r]; }
                return roles[r];
            }, (r,id) => {
                roles[r] = id;
                if (id == "usb") { late = true; throw new IOException("write committed late"); }
            }, Previous);
        } catch (IOException) { failedWrite = true; }
        Check(failedWrite && roles.SequenceEqual(Previous), "late write was left in effect after failure");
    }

    sealed class Replay : PanelAudio
    {
        public string[] Roles;
        public override string[] Outputs() { return Copy(Roles); }
        public override string[] Inputs() { throw new Exception("output-only undo read an input"); }
        public override void RouteInputs(string[] targets,string[] expected) { throw new Exception("output-only undo changed input"); }
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            RouteTransaction.Apply(targets, i => Roles[i], (i,id) => Roles[i] = id, expected);
        }
    }

    static void Undo()
    {
        var route = new Replay { Roles = new[] { "usb", "usb", "headset" } };
        var entry = new DecisionRecord { Result = "applied", Before = Copy(Previous), After = route.Outputs(), Target = "usb" };
        route.Restore(entry);
        Check(route.Roles.SequenceEqual(Previous), "new record with separate call default");
        entry.Result = "prepared";
        route.Roles[0] = "usb";
        route.Restore(entry);
        Check(route.Roles.SequenceEqual(Previous), "interrupted mixed default");
        entry.Result = "applied";
        route.Roles = new[] { "usb", "usb", "external" };
        bool refused = false;
        try { route.Restore(entry); } catch (InvalidOperationException) { refused = true; }
        Check(refused && route.Roles[2] == "external", "stale communication default not preserved");
        entry.After = null;
        route.Roles = Copy(Next);
        route.Restore(entry);
        Check(route.Roles.SequenceEqual(Previous), "legacy record with no After");
    }

    sealed class Pair : PanelAudio
    {
        public string[] Out = Copy(Previous), In = { "desk", "desk", "mic" };
        public int Writes;
        public bool Outside;
        public override string[] Outputs() { return Copy(Out); }
        public override string[] Inputs()
        {
            if (Outside && Out[1] == "usb") { Outside = false; Out[0] = "external"; }
            return Copy(In);
        }
        public override void RouteOutputs(string[] targets,string[] expected)
        {
            Writes++;
            RouteTransaction.Apply(targets, i => Out[i], (i,id) => Out[i] = id, expected);
        }
        public override void RouteInputs(string[] targets,string[] expected)
        {
            Writes++;
            RouteTransaction.Apply(targets, i => In[i], (i,id) => In[i] = id, expected);
        }
    }

    static void PairedRace()
    {
        var pair = new Pair { Outside = true };
        var before = pair.Inputs();
        bool refused = false;
        try { pair.RoutePair(Next, Previous, new[] { "mic", "mic", "mic" }, before); }
        catch (InvalidOperationException) { refused = true; }
        Check(refused && pair.In.SequenceEqual(before) && pair.Out.SequenceEqual(new[] { "external", "speakers", "headset" }),
            "lost the competing playback choice or left the microphone redirected");
    }

    static void IncompleteHistory()
    {
        var pair = new Pair { Out = Copy(Next) };
        var entry = new DecisionRecord { Result = "applied", Before = Previous, Target = "usb",
            InputBefore = new[] { "mic", "mic", "mic" }, InputAfter = null };
        bool refused = false;
        try { pair.Restore(entry); } catch (InvalidOperationException) { refused = true; }
        Check(refused && pair.Writes == 0, "restored input without its expected snapshot");
        entry.Result = "prepared";
        entry.InputBefore = null;
        entry.After = new[] { "usb" };
        refused = false;
        try { pair.Restore(entry); } catch (InvalidOperationException) { refused = true; }
        Check(refused && pair.Writes == 0, "accepted malformed output history");
    }

    static string[] Triple(int value)
    {
        return new[] { (value % 3).ToString(), (value / 3 % 3).ToString(), (value / 9).ToString() };
    }
    static void FaultSweep()
    {
        // Three possible endpoints for each role. Simulate any combination
        // of console -> media, console -> calls and media -> calls.
        int cases = 0;
        for (int links = 0; links < 8; links++)
        for (int a = 0; a < 27; a++)
        for (int b = 0; b < 27; b++)
        for (int fault = -2; fault < 6; fault++)
        {
            var roles = Triple(a);
            bool injected = false, refused = false;
            try {
                RouteTransaction.Apply(Triple(b), i => roles[i], (i,id) => {
                    roles[i] = id;
                    if (i == 0 && (links & 1) != 0) roles[1] = id;
                    if (i == 0 && (links & 2) != 0) roles[2] = id;
                    if (i == 1 && (links & 4) != 0) roles[2] = id;
                    if (i + 3 == fault && !injected) { injected = true; throw new IOException("reported after commit"); }
                }, Triple(a), null, () => {
                    if (fault == -1 || fault >= 3) return;
                    if (fault >= 0) roles[fault] = "external";
                    injected = true;
                    throw new IOException("endpoint disconnected");
                });
            } catch (IOException) { refused = true; }
            var wanted = Triple(injected ? a : b);
            if (fault >= 0 && fault < 3) wanted[fault] = "external";
            if (refused != injected || !roles.SequenceEqual(wanted))
                throw new Exception("links=" + links + " old=" + a + " new=" + b + " fault=" + fault);
            cases++;
        }
        Console.WriteLine("Verified {0} synthetic default-role combinations.", cases);
    }

    static void AllRoleCombinations()
    {
        for (int mask = 0; mask < 8; mask++) {
            var roles = Previous.Select((id,r) => (mask & (1 << r)) == 0 ? id : "USB").ToArray();
            var expected = Copy(roles);
            var writes = new List<int>();
            var old = RouteTransaction.Apply(Next, r => roles[r], (r,id) => {
                writes.Add(r); roles[r] = id;
            }, expected);
            Check(old.SequenceEqual(expected) && roles.SequenceEqual(Next, StringComparer.OrdinalIgnoreCase), "mixed snapshot");
            Check(writes.SequenceEqual(Enumerable.Range(0,3).Where(r => (mask & (1 << r)) == 0)), "unnecessary writes");
        }
    }

    public static int Main()
    {
        Run("console and media linked", () => Coupled(1));
        Run("all three roles linked", () => Coupled(2));
        Run("delayed publication", Delayed);
        Run("timeout and compensation", Timeout);
        Run("confirmed role reverted", ConflictAfterObservation);
        Run("external role change", External);
        Run("coupled rollback", CoupledRollback);
        Run("external choice of another role's endpoint", ConcurrentChoice);
        Run("keep calls and undo", () => KeepCalls(false));
        Run("separate call selection preserved on rollback", () => KeepCalls(true));
        Run("delayed linked calls",()=>KeepLateCalls(false));
        Run("external call selection after delayed read",()=>KeepLateCalls(true));
        Run("transient read failure", BusyRead);
        Run("delayed commit after failure", LateFailure);
        Run("new and legacy undo records", Undo);
        Run("paired commit rechecks both flows", PairedRace);
        Run("malformed paired history stays read-only", IncompleteHistory);
        Run("all mixed defaults", AllRoleCombinations);
        Run("fault sweep", FaultSweep);
        Console.WriteLine("Route reliability: {0} passed, {1} failed.", passed, failed);
        return failed == 0 ? 0 : 1;
    }
}
