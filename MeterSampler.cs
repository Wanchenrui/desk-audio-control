using System;
using System.Diagnostics;
using System.Threading;

// Core Audio's meter handles stay on the same MTA thread for their entire
// lifetime. The UI only takes the last result, never waits for a USB driver
// and never queues another frame behind one that's already pending.
internal sealed class MeterSampler : IDisposable
{
    readonly object sync=new object();
    readonly AutoResetEvent wake=new AutoResetEvent(false);
    readonly string[] target=new string[2];
    readonly float[] last=new float[2];
    readonly PanelAudio audio;
    Thread worker;
    bool disposed;
    int generation;

    public MeterSampler(PanelAudio audio) { this.audio=audio; }

    public void Frame(string output,string input,out float left,out float right)
    {
        lock(sync) {
            left=right=0;
            if (disposed) return;
            bool changed=false;
            if (target[0]!=output) { target[0]=output; last[0]=0; changed=true; }
            if (target[1]!=input) { target[1]=input; last[1]=0; changed=true; }
            if (changed) generation++;
            if (output==null && input==null) {
                if (worker!=null && changed) wake.Set();
                return;
            }
            if (worker==null) {
                worker=new Thread(Run) { Name="DeskAudio meters",IsBackground=true };
                worker.SetApartmentState(ApartmentState.MTA);
                worker.Start();
            }
            left=last[0]; right=last[1];
            wake.Set();
        }
    }
    public void Pause()
    {
        float a,b; Frame(null,null,out a,out b);
    }
    void Run()
    {
        var meters=new[]{new AudioCore.PeakMeter(),new AudioCore.PeakMeter()};
        var retry=new long[2];
        var ids=new string[2];
        var time=Stopwatch.StartNew();
        try {
            for(;;) {
                wake.WaitOne();
                int version;
                lock(sync) {
                    if (disposed) return;
                    version=generation;
                    for(int f=0;f<2;f++) if (ids[f]!=target[f]) { ids[f]=target[f]; retry[f]=0; }
                }
                for(int f=0;f<2;f++) {
                    string id=ids[f];
                    if (id==null) { meters[f].Reset(); continue; }
                    if (retry[f]>time.ElapsedMilliseconds) continue;
                    float peak;
                    try { peak=audio.Meter(meters[f],id); }
                    catch (Exception) {
                        // Missing IAudioMeterInformation is not a route failure.
                        meters[f].Reset(); peak=0; retry[f]=time.ElapsedMilliseconds+2500;
                    }
                    lock(sync) {
                        if (disposed) return;
                        if (generation==version) last[f]=peak;
                    }
                }
            }
        } finally {
            foreach(var meter in meters) meter.Dispose();
            wake.Dispose();
        }
    }
    public void Dispose()
    {
        lock(sync) {
            if (disposed) return;
            disposed=true;
            if (worker==null) wake.Dispose(); else wake.Set();
        }
    }
}
