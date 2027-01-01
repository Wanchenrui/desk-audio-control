using System;
using System.Threading.Tasks;
using System.Windows.Forms;

// One write at a time, latest pointer position wins. The UI and the COM
// writer never look up a target by row number. The final position is
// flushed immediately on release and verified against the driver's value.
internal sealed class VolumeWriter : IDisposable
{
    readonly Timer timer=new Timer { Interval=23 };
    readonly PanelAudio audio;
    readonly Action<string,int> confirm;
    readonly Action<string> fail;
    readonly int flow;
    bool running,pending,urgent,disposed;
    int revision,value;
    string endpoint;

    public VolumeWriter(PanelAudio audio,int defaultFlow,Action<string,int> confirm,Action<string> fail)
    {
        this.audio=audio; flow=defaultFlow;
        this.confirm=confirm; this.fail=fail;
        timer.Tick+=delegate { timer.Stop(); Flush(); };
    }
    public bool Busy { get { return running || pending; } }
    public void Bind(string id)
    {
        if (String.Equals(endpoint,id,StringComparison.OrdinalIgnoreCase)) return;
        endpoint=id; revision++;
        pending=urgent=false;
        timer.Stop();
    }
    public void Push(int n,bool dragging)
    {
        if (disposed || endpoint==null) return;
        value=n;
        pending=true;
        if (!dragging) Flush();
        else if (!timer.Enabled && !running) timer.Start();
    }
    public async void Flush()
    {
        if (!pending || disposed) return;
        if (running) { urgent=true; return; }
        running=true; pending=urgent=false;
        timer.Stop();
        int serial=revision,n=value;
        string id=endpoint;
        bool rebound=false;
        try {
            int measured=await Task.Run(delegate {
                if (flow>=0 && !String.Equals(audio.Default(flow,1),id,StringComparison.OrdinalIgnoreCase)) {
                    rebound=true;
                    throw new InvalidOperationException("默认设备已变，已停止调节。");
                }
                audio.SetLevel(id,n);
                return audio.Level(id);
            });
            if (!disposed && serial==revision && !pending) confirm(id,measured);
        }
        catch (Exception e) {
            // A failed intermediate write must not discard a newer
            // pointer position. A new default, however, cancels the gesture.
            if (!disposed && serial==revision && (rebound || !pending)) {
                pending=urgent=false; timer.Stop(); fail(e.Message);
            }
        }
        finally {
            running=false;
            if (disposed) timer.Dispose();
            else if (pending) { if (urgent) Flush(); else timer.Start(); }
        }
    }
    public void Dispose()
    {
        pending=false; disposed=true; timer.Stop();
        if (!running) timer.Dispose();
    }
}
