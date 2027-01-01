using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// The calibration strip controls the selected endpoint directly. Choosing
// a device for a reference track or a microphone check never reroutes it.
internal sealed partial class AudioPanel
{
    Surface tuneDeck;
    Caption tuneReading,levelSource;
    FlatSlider tuneLevel;
    PillButton tuneMute;
    VolumeWriter tuneWriter;
    string tuneId;
    int tuneSerial;
    bool readingTune,repeatTune;
    bool headphonesShown;
    TuneEndpoint TunePort { get { return tuneTab==1 ? TuneIn : TuneOut; } }
    bool TunePresent(TuneEndpoint endpoint)
    {
        if (endpoint==null) return false;
        var live=EndpointView.Find(groups,endpoint.Port.Flow,endpoint.Port.Id);
        return live!=null && DevicePresence.Available(live);
    }

    void BuildTuneLevel(Panel page)
    {
        tuneDeck=new Surface { Deck=true }; page.Controls.Add(tuneDeck);
        levelSource=Cap(tuneDeck,"",10f,true,Tone.Ink); levelSource.FixedInk=Theme.DeckLabel;
        tuneLevel=new FlatSlider { Fader=true,Enabled=false };
        tuneReading=Cap(tuneDeck,"—",18f,false,Tone.Ink); tuneReading.Numeric=true;
        tuneReading.Align=System.Drawing.ContentAlignment.MiddleRight; tuneReading.FixedInk=Theme.DeckInk;
        tuneMute=new PillButton { Kind=ButtonLook.Deck,Text="静音",Enabled=false };
        tuneDeck.Controls.Add(tuneLevel); tuneDeck.Controls.Add(tuneMute);
        tuneMute.Click+=async delegate {
            var endpoint=TunePort;
            if (!TunePresent(endpoint) || tuningJob!=null) return;
            try { await ApplyMute(endpoint.Port,!tuneMute.On,false); }
            catch(Exception e) { if (!closing && !IsDisposed) TuneMessage(e.Message,true); }
        };
        tuneWriter=new VolumeWriter(audio,-1,(id,value)=>{
            if (closing || IsDisposed || !Same(tuneId,id)) return;
            tuneSerial++;
            if (!tuneLevel.Dragging) {
                tuneReading.Text=value+"%";
                tuneLevel.Set(value);
            }
            var selected=TunePort;
            if (selected!=null && selected.Port.Flow==0 && Same(selected.Port.Id,id))
                QueueComfort(selected.Group.Key,id,value,1500);
            RefreshLevels();
        },message=>{
            if (closing || IsDisposed) return;
            tuneLevel.CancelDrag(); TuneMessage(message,true); ReadTuneLevel();
        });
        tuneLevel.ValueChanged+=delegate {
            var selected=TunePort;
            if (!TunePresent(selected) || !Same(tuneId,selected.Port.Id) || tuningJob!=null) {
                tuneLevel.CancelDrag(); return;
            }
            if (ramp!=null && Same(ramp.Endpoint,tuneId)) StopLanding();
            tuneSerial++;
            levelRevision[selected.Port.Flow]++;
            quietUntil=clock.ElapsedMilliseconds+30000;
            tuneReading.Text=tuneLevel.Value+"%";
            tuneWriter.Push(tuneLevel.Value,tuneLevel.Dragging);
        };
        tuneLevel.DragEnded+=delegate { tuneWriter.Flush(); };
    }
    void LayoutTuneLevel(int y,int width,bool compact)
    {
        int h=P(compact ? 57 : 70),pad=P(28);
        tuneDeck.SetBounds(0,y,width,h);
        levelSource.SetBounds(pad,0,P(106),h);
        tuneMute.SetBounds(width-pad-P(100),(h-P(32))/2,P(100),P(32));
        tuneReading.SetBounds(tuneMute.Left-P(96),0,P(78),h);
        tuneLevel.SetBounds(pad+P(98),(h-P(39))/2,tuneReading.Left-pad-P(101),P(39));
    }
    void BindTuneLevel()
    {
        var selected=TunePort;
        string id=TunePresent(selected) ? selected.Port.Id : null;
        bool changed=!Same(tuneId,id);
        if (changed) {
            tuneId=id; tuneWriter.Bind(id); tuneSerial++;
            tuneLevel.CancelDrag(); tuneLevel.Set(0); tuneReading.Text="—";
            tuneMute.On=false; tuneMute.Text="静音";
            tuneLevel.Enabled=tuneMute.Enabled=false;
        }
        int flow=tuneTab==1 ? 1 : 0;
        string label=flow==1 ? "输入" : "输出";
        bool separate=selected!=null && !Same(id,flow==1 ? defaultIn : defaultOut);
        portLabel.Text=selected==null ? (flow==1 ? "录音设备" : "播放设备") : (separate ? "非默认" : "默认")+label;
        portLabel.Role=separate ? Tone.Warn : Tone.Muted;
        levelSource.Text=separate ? "此设备音量" : label+"音量";
        tuneLevel.AccessibleName=(selected==null ? "" : selected.Port.Name)+" "+levelSource.Text;
        if (tuningJob!=null || id==null) {
            tuneLevel.Enabled=tuneMute.Enabled=false;
            return;
        }
        if (changed || !tuneLevel.Enabled || !tuneMute.Enabled) ReadTuneLevel();
    }
    async void ReadTuneLevel()
    {
        if (closing || IsDisposed || !PanelVisible || rail.Index!=TunePageIndex || tuningJob!=null ||
            tuneId==null || tuneTab==2 || tuneLevel.Dragging || tuneWriter.Busy) return;
        if (readingTune) { repeatTune=true; return; }
        var id=tuneId; int serial=tuneSerial;
        readingTune=true;
        try {
            var current=await Task.Run(()=>ReadLevel(id));
            if (closing || IsDisposed || tuningJob!=null || serial!=tuneSerial || !Same(id,tuneId) ||
                tuneLevel.Dragging || tuneWriter.Busy) return;
            tuneLevel.Enabled=current.Level>=0;
            tuneLevel.Set(Math.Max(0,current.Level));
            tuneReading.Text=current.Level>=0 ? current.Level+"%" : "—";
            bool m=current.Muted==true;
            tuneMute.Enabled=current.Muted.HasValue && !writingMute[tuneTab==1 ? 1 : 0];
            tuneMute.On=m; tuneMute.Text=m ? "取消静音" : "静音";
            tuneMute.Symbol=tuneTab==1 ? (m ? Mark.MuteMic : Mark.Mic) : (m ? Mark.MuteSpeaker : Mark.Speaker);
            tuneMute.AccessibleName=levelSource.Text+ "，"+tuneMute.Text;
        } catch(Exception error) {
            if (!closing && !IsDisposed && serial==tuneSerial) TuneMessage(error.Message,true);
        } finally {
            readingTune=false;
            if (repeatTune && !closing && !IsDisposed) { repeatTune=false; ReadTuneLevel(); }
        }
    }
}
