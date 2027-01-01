using System;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

internal static class RouteTransaction
{
    internal static bool Equal(string a,string b) { return String.Equals(a,b,StringComparison.OrdinalIgnoreCase); }
    internal static bool BusyRead(COMException error)
    {
        return error.ErrorCode==unchecked((int)0x80010001) || error.ErrorCode==unchecked((int)0x8001010A);
    }
    static readonly string[] RoleNames = { "系统", "媒体", "通话" };

    // A policy write can return before the new default becomes visible. Share one
    // small retry budget across all three roles. Only reads can be retried.
    sealed class Reader
    {
        readonly Func<int,string> read;
        int remaining;
        internal Reader(Func<int,string> read, int count) { this.read = read; remaining = count; }
        bool Wait()
        {
            if (remaining == 0) return false;
            remaining--;
            Thread.Sleep(8);
            return true;
        }
        internal string Get(int role)
        {
            for (;;)
            {
                try { return read(role); }
                catch (COMException error)
                {
                    if (!BusyRead(error) || !Wait())
                        throw;
                }
            }
        }
        internal string AfterWrite(int role, string previous)
        {
            string current = Get(role);
            while ((current == null || Equal(current,previous)) && Wait()) current = Get(role);
            return current;
        }
    }

    static InvalidOperationException Conflict(int role)
    {
        return new InvalidOperationException("切换时，" + RoleNames[role] + "的默认设备发生了变化。");
    }

    internal static void Validate(string[] targets)
    {
        if (targets == null || targets.Length != 3 || targets.Any(String.IsNullOrEmpty))
            throw new InvalidOperationException("默认设备记录不完整，无法切换。");
    }

    public static string[] Apply(string[] targets, Func<int,string> read, Action<int,string> write, string[] expected,
        Action writesComplete = null, Action verifyEndpoints = null)
    {
        Validate(targets);
        var reader = new Reader(read,6);
        // Read the usual first write (console) last. This also checks the
        // sibling defaults just before a potentially linked policy change.
        var old = new string[3];
        for (int i = 2; i >= 0; i--) old[i] = reader.Get(i);
        if (expected != null && !old.SequenceEqual(expected,StringComparer.OrdinalIgnoreCase))
            throw new InvalidOperationException("默认设备已变化，已保留当前选择。");
        var before = (string[])old.Clone();
        var touched = new bool[3];
        var confirmed = new bool[3];
        int last = -1;
        Action<int> confirm = role => {
            bool pending = touched[role] && !confirmed[role];
            string current = pending ? reader.AfterWrite(role,before[role]) : reader.Get(role);
            if (!Equal(current,targets[role]))
            {
                if (current == null || (pending && Equal(current,before[role])))
                    throw new InvalidOperationException("Windows 没有确认" + RoleNames[role] + "的默认设备，请刷新后重试。");
                throw Conflict(role);
            }
            confirmed[role] = true;
        };
        try
        {
            for (int role = 0; role < 3; role++)
            {
                if (last < 0)
                {
                    if (Equal(old[role],targets[role])) continue;
                    if (!Equal(reader.Get(role),old[role])) throw Conflict(role);
                }
                else
                {
                    for (int earlier = 0; earlier < role; earlier++) confirm(earlier);
                    // Only a move to the endpoint we just wrote can be a linked
                    // change. Check the role we are about to write last.
                    for (int i = 2; i >= role; i--)
                    {
                        string current = reader.Get(i);
                        if (Equal(current,before[i])) continue;
                        if (!Equal(current,targets[last])) throw Conflict(i);
                        before[i] = current;
                    }
                    // A linked communications change can become visible
                    // one read after multimedia. Give it its own check
                    // even when the previous observation matched the pin.
                    if (Equal(before[role],targets[role])) continue;
                }
                last = role;
                touched[role] = true; // A driver can commit and then report failure.
                write(role,targets[role]);
            }
            if (writesComplete != null) writesComplete();
            for (int role = 0; role < 3; role++) confirm(role);
            if (verifyEndpoints != null) verifyEndpoints();
            return old;
        }
        catch (Exception cause)
        {
            if (last >= 0 && !Restore(new Reader(read,3),write,old,before,targets,touched,confirmed,last))
                throw new InvalidOperationException("未能还原全部默认设备，请核对 Windows 声音设置。",cause);
            throw;
        }
    }

    static bool Restore(Reader reader, Action<int,string> write, string[] old, string[] before,
        string[] targets, bool[] touched, bool[] confirmed, int last)
    {
        // Snapshot intervening choices before compensation. Restore broad defaults
        // first, then a separate call device if a rollback write moved it too.
        var observed = new string[3];
        var restore = new string[3];
        bool complete = true;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                string current = observed[i] = touched[i] && !confirmed[i] ?
                    reader.AfterWrite(i,before[i]) : reader.Get(i);
                // A confirmed role that subsequently diverged is no longer
                // ours, even if it now points at another role's target.
                bool ours = confirmed[i] ? Equal(current,targets[i]) :
                    (touched[i] && Equal(current,targets[i])) || Equal(current,before[i]) ||
                    (i > last && Equal(current,targets[last]));
                restore[i] = ours ? old[i] : current;
            }
            catch (Exception) { complete = false; }
        }
        string linked = null;
        for (int i = 0; i < 3; i++)
        {
            try
            {
                for (int j = 2; j >= i; j--)
                {
                    string current = reader.Get(j);
                    if (Equal(current,observed[j])) continue;
                    if (linked == null || !Equal(current,linked)) restore[j] = current;
                    observed[j] = current;
                }
                if (Equal(observed[i],restore[i])) continue;
                if (String.IsNullOrEmpty(restore[i])) { complete = false; continue; }
                linked = restore[i];
                write(i,linked);
                if (!Equal(reader.AfterWrite(i,observed[i]),linked)) complete = false;
            }
            catch (Exception) { complete = false; }
        }
        // Restoring a later role can itself disturb an earlier one. Never
        // enter a write loop against such a driver or a competing application.
        for (int i = 0; i < 2; i++)
        {
            try { if (!Equal(reader.Get(i),restore[i])) complete = false; }
            catch (Exception) { complete = false; }
        }
        return complete;
    }
}
