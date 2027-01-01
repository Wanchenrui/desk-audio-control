using System;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using System.Threading.Tasks;

internal sealed partial class AudioPanel
{
    // The dialog owns an immutable endpoint ID. A newly inserted device
    // cannot inherit its fader, even if it occupies the same display row.
    void InspectPort(EndpointView row)
    {
        var p=row.Port;
        var g=row.Group;
        Action follow=null;
        using (var tip=new ToolTip())
        using (var dialog=new DpiWindow(this) {
            Icon=Icon, Text=p.Flow==0 ? "输出设备" : "输入设备", Font=Theme.Face(this,9.5f),
            FormBorderStyle=FormBorderStyle.FixedDialog, MaximizeBox=false, MinimizeBox=false,
            ShowInTaskbar=false, StartPosition=FormStartPosition.CenterParent, KeyPreview=true,
            AutoScaleMode=AutoScaleMode.None, BackColor=Theme.Surface, ForeColor=Theme.Ink
        }) {
            int x=P(24),width=P(492),w=width-2*x,y=P(16);
            var name=Cap(dialog,row.Title,13.5f,true,Tone.Ink);
            name.SetBounds(x,y,w,P(32)); y+=P(34);
            string format=(p.Channels>0 ? p.Channels+" 声道" : "")+
                (p.MixRate>0 ? "    "+(p.MixRate/1000.0).ToString("0.###")+" kHz" : "");
            string device=String.IsNullOrEmpty(p.Name) || p.Name==row.Title ? g.Name : p.Name;
            string suffix=" ("+row.Title+")";
            if (device==row.Title) device="";
            else if (device!=null && device.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))
                device=device.Substring(0,device.Length-suffix.Length);
            tip.SetToolTip(name,p.Name);
            var note=Cap(dialog,String.Join("    ",new[]{device,row.Kind,format.Trim()}.Where(z=>!String.IsNullOrWhiteSpace(z)).Distinct(StringComparer.OrdinalIgnoreCase))+
                (p.Presence==null || g.Virtual || p.Presence.MaxLevel>0 ? "" : "\n"+p.Presence.Reason),9.5f,false,Tone.Muted);
            note.Wrap=true;
            int infoH=Theme.MeasureWrapped(note.Text,Theme.Face(this,note.Pt),w)+P(6);
            note.SetBounds(x,y,w,infoH); y+=infoH+P(14);
            var value=Cap(dialog,"—",11f,true,Tone.Ink);
            value.Align=ContentAlignment.MiddleRight;
            var slider=new FlatSlider { AccessibleName="调节 "+row.Title+" 的音量",Enabled=false };
            dialog.Controls.Add(slider);
            var feedback=Cap(dialog,"",9.5f,false,Tone.Muted);
            feedback.Wrap=true;
            var localMute=new PillButton { AccessibleName="静音或取消静音", Text="静音",Kind=ButtonLook.Ghost,Enabled=false };
            dialog.Controls.Add(localMute);
            localMute.SetBounds(x,y,P(95),P(34));
            slider.SetBounds(localMute.Right+P(12),y,w-P(164),P(34));
            value.SetBounds(width-x-P(58),y,P(58),P(34)); y+=P(52);
            var label=Cap(dialog,"设备用途",10f,true,Tone.Ink);
            label.SetBounds(x,y,P(96),P(34));
            var mode=new PillButton { Kind=ButtonLook.Menu,AccessibleName="选择设备用途" };
            dialog.Controls.Add(mode);
            mode.SetBounds(x+P(100),y,w-P(100),P(34)); y+=P(36);
            var help=Cap(dialog,"用途只影响轮换和自动选择。这里的音量仅作用于此设备。",9f,false,Tone.Muted);
            help.SetBounds(x,y,w,P(30)); y+=P(40);
            Func<bool> available=()=>ports[p.Flow].Any(v=>Same(v.Port.Id,p.Id) && v.Available);
            Action refresh=delegate {
                mode.Text=modeText[Math.Max(0,Array.IndexOf(modes,SmartPolicy.Mode(g)))];
            };
            refresh();
            mode.Click+=delegate {
                ThemedMenu.Choose(mode,modeText,Array.IndexOf(modes,SmartPolicy.Mode(g)),n=>{
                    try {
                        SmartPolicy.SetMode(g,modes[n]); pendingRoute=null; RefreshSmartSettings(); refresh();
                        feedback.Role=Tone.Good; feedback.Text="已保存，下次接入时仍使用此设置。";
                        bus.Publish(ScanReason.Refresh);
                    } catch(Exception error) { feedback.Role=Tone.Bad; feedback.Text=error.Message; }
                });
            };

            var actions=new System.Collections.Generic.List<PillButton>();
            Action<string,Action> add=(title,handler)=>{
                var button=new PillButton { Kind=ButtonLook.Soft,Text=title,AccessibleName=title };
                button.Click+=delegate {
                    if (!available()) { feedback.Role=Tone.Warn; feedback.Text="端口已断开。"; return; }
                    follow=handler; dialog.Close();
                };
                dialog.Controls.Add(button); actions.Add(button);
            };
            if (p.Flow==0) {
                if (p.Channels==2 || p.Channels==0) add("左右平衡",()=>AdjustBalance(p));
                add("声音增强",()=>Enhancements(p));
                if (!g.Virtual) add("耳机 EQ",()=>OpenTuning(p,2));
            } else if (!g.Virtual) add("麦克风检查",()=>OpenTuning(p,1));
            if (actions.Count>0) {
                int bw=Math.Min(P(148),(w+P(8))/actions.Count-P(8));
                for(int i=0;i<actions.Count;i++) actions[i].SetBounds(x+i*(bw+P(8)),y,bw,P(34));
                y+=P(42);
            }
            feedback.SetBounds(x,y,w,P(41)); y+=P(12);
            var all=new PillButton { Kind=ButtonLook.Ghost,Text="默认和通话都用它",AccessibleName="将默认和通话都设为 "+row.Title };
            var done=new PillButton { Kind=ButtonLook.Solid,Text="关闭",AccessibleName="关闭设备详情" };
            all.SetBounds(x,y,P(164),P(36)); done.SetBounds(width-x-P(88),y,P(88),P(36));
            all.Click+=delegate { follow=()=>RequestSwitch(p,RouteScope.All); dialog.Close(); };
            done.Click+=delegate { dialog.Close(); };
            dialog.Controls.Add(all); dialog.Controls.Add(done);
            dialog.AutoScroll=true;
            dialog.AutoScrollMargin=new Size(0,P(16));
            Action arrange=delegate {
                var screen=Screen.FromControl(dialog.Visible ? (Control)dialog : this).WorkingArea;
                Func<int,int> px=n=>Theme.Px(dialog,n);
                feedback.Visible=!String.IsNullOrEmpty(feedback.Text);
                int message=String.IsNullOrEmpty(feedback.Text) ? 0 :
                    Math.Max(px(25),Theme.MeasureWrapped(feedback.Text,Theme.Face(dialog,feedback.Pt),feedback.Width)+px(5));
                feedback.Height=message;
                all.Top=done.Top=feedback.Top+message+px(12);
                dialog.ClientSize=new Size(px(492),Math.Min(screen.Height-px(60),done.Bottom+px(22)));
            };
            feedback.TextChanged+=delegate { arrange(); };
            arrange();
            dialog.KeyDown+=(s,e)=>{ if (e.KeyCode==Keys.Escape) dialog.Close(); };
            Action<string> warn=message=>{ feedback.Text=message; feedback.Role=Tone.Bad; };
            int revision=0;
            var writer=new VolumeWriter(audio,-1,(id,n)=>{
                revision++;
                if (!slider.Dragging) { slider.Set(n); value.Text=n+"%"; }
                if (p.Flow==0 && !g.Virtual) QueueComfort(g.Key,p.Id,n,1500);
            },warn);
            using (writer)
            using (var poll=new Timer { Interval=620 }) {
                writer.Bind(p.Id);
                bool reading=false;
                Action sync=async delegate {
                    bool online=available();
                    var roles=p.Flow==0 ? expectedOutputs : expectedInputs;
                    all.Enabled=online && roles!=null && (!roles.All(id=>Same(id,p.Id)) || !FollowsDefault(p.Flow,roles));
                    foreach(var item in actions) item.Enabled=online;
                    if (!online) {
                        revision++; slider.CancelDrag(); writer.Bind(null);
                        localMute.Enabled=slider.Enabled=false;
                        warn("端口已断开。"); return;
                    }
                    writer.Bind(p.Id);
                    if (slider.Dragging || writer.Busy || reading) return;
                    int version=revision;
                    reading=true;
                    try {
                        var current=await Task.Run(()=>ReadLevel(p.Id));
                        if (version!=revision || dialog.IsDisposed || !dialog.Visible || !available() ||
                            slider.Dragging || writer.Busy) return;
                        slider.Enabled=current.Level>=0;
                        slider.Set(Math.Max(0,current.Level));
                        value.Text=current.Level>=0 ? current.Level+"%" : "—";
                        localMute.On=current.Muted==true;
                        localMute.Text=localMute.On ? "取消静音" : "静音";
                        localMute.Enabled=current.Muted.HasValue && !writingMute[p.Flow];
                        if (!slider.Enabled || !current.Muted.HasValue) warn("部分音量控制不可用。");
                        else if (feedback.Text=="端口已断开。" || feedback.Text=="部分音量控制不可用。") feedback.Text="";
                    } catch(Exception error) {
                        if (!dialog.IsDisposed && dialog.Visible && version==revision) warn(error.Message);
                    } finally { reading=false; }
                };
                localMute.Click+=async delegate {
                    try {
                        if (!available()) throw new InvalidOperationException("这个端口已断开。");
                        revision++; localMute.Enabled=false;
                        await ApplyMute(p,!localMute.On,false);
                    } catch(Exception error) {
                        if (!dialog.IsDisposed && dialog.Visible) warn(error.Message);
                    } finally {
                        if (!dialog.IsDisposed && dialog.Visible) { revision++; sync(); }
                    }
                };
                slider.ValueChanged+=delegate {
                    if (!available()) { slider.CancelDrag(); return; }
                    if (ramp!=null && Same(ramp.Endpoint,p.Id)) StopLanding();
                    revision++; quietUntil=clock.ElapsedMilliseconds+30000;
                    value.Text=slider.Value+"%"; writer.Push(slider.Value,slider.Dragging);
                };
                slider.DragEnded+=delegate { writer.Flush(); };
                bool finishing=false;
                dialog.FormClosing+=(s,e)=>{
                    if (e.CloseReason!=CloseReason.UserClosing || !writer.Busy) return;
                    writer.Flush(); finishing=true; e.Cancel=true; poll.Interval=30;
                };
                poll.Tick+=delegate {
                    if (finishing) { if (!writer.Busy) dialog.Close(); }
                    else sync();
                };
                dialog.Shown+=delegate { sync(); poll.Start(); };
                dialog.ShowDialog(this);
            }
        }
        RefreshLevels();
        if (follow!=null) follow();
    }

    void OpenTuning(AudioItem target,int tab)
    {
        if (EndpointView.Find(groups,target.Flow,target.Id)==null) throw new InvalidOperationException("设备已断开。");
        rail.Index=TunePageIndex;
        var box=target.Flow==0 ? outputBox : inputBox;
        var endpoint=box.Items.Cast<TuneEndpoint>().FirstOrDefault(p=>Same(p.Port.Id,target.Id));
        if (endpoint==null) throw new InvalidOperationException("找不到这个调音端口。");
        box.SelectedItem=endpoint;
        SelectTuneTab(tab);
    }
}
