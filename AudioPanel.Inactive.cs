using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    static string StateText(int state)
    {
        switch (state) {
            case 2: return "已禁用";
            case 4: return "旧记录";
            case 8: return "未连接";
            default: return "不可用";
        }
    }
    static string DeviceHint(int state)
    {
        switch (state) {
            case 2: return "在系统声音面板的空白处右键，勾选“显示禁用的设备”，再右键启用这台设备。";
            case 4: return "Windows 还存有这条记录。请检查连接，或在设备管理器中查看声卡是否启用。";
            case 8: return "请检查插头或蓝牙连接，连好后点“重新查找”。可用的设备会回到主面板。";
            default: return "刚接上设备？请等几秒，再按 F5。";
        }
    }
    void FindMissingDevices()
    {
        var area=Screen.FromControl(this).WorkingArea;
        using (var dialog=new DpiWindow(this) {
            Text="查找设备",Icon=Icon,Font=Theme.Face(this,9.5f),
            AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,
            ClientSize=new Size(Math.Min(P(754),area.Width-P(40)),Math.Min(P(498),area.Height-P(60))),
            ShowInTaskbar=false,KeyPreview=true,BackColor=Theme.Window,ForeColor=Theme.Ink
        }) {
            Func<int,int> dip=n=>Theme.Px(dialog,n);
            dialog.MinimumSize=new Size(Math.Min(dialog.Width,dip(610)),Math.Min(dialog.Height,dip(390)));
            var title=Cap(dialog,"暂时不可用的设备",12f,true,Tone.Ink);
            var searchLabel=Cap(dialog,"名称",9.5f,false,Tone.Muted);
            var search=new TextBox { AccessibleName="按设备名称筛选",Font=Theme.Face(dialog,10f),BackColor=Theme.Surface,ForeColor=Theme.Ink,
                BorderStyle=BorderStyle.FixedSingle,MaxLength=256 };
            dialog.Controls.Add(search);
            var list=new DetailTable(dialog,"Windows 暂时不可用的音频设备") { Name="InactivePorts" };
            dialog.Controls.Add(list);
            list.Columns.Add("类型",dip(80)); list.Columns.Add("设备名称"); list.Columns.Add("状态",dip(116));
            var statusLine=Cap(dialog,"正在查找…",9.5f,false,Tone.Muted);
            var note=Cap(dialog,"",9.5f,false,Tone.Ink); note.Wrap=true;
            var refresh=new PillButton { Text="重新查找",Symbol=Mark.Refresh,Kind=ButtonLook.Ghost,AccessibleName="重新查找，F5" };
            dialog.Controls.Add(refresh);
            bool returned=false,busy=false,again=false;
            Action<int> open=flow=>{
                try {
                    Process.Start(Path.Combine(Environment.SystemDirectory,"control.exe"),"mmsys.cpl,,"+flow);
                    returned=true;
                } catch (Exception error) { note.Text="未能打开系统声音设置。"+error.Message; }
            };
            var outButton=Pill(dialog,"系统播放设置",ButtonLook.Soft,"打开 Windows 播放设置",()=>open(0));
            var inButton=Pill(dialog,"系统录音设置",ButtonLook.Soft,"打开 Windows 录音设置",()=>open(1));
            Action layout=delegate {
                int w=dialog.ClientSize.Width,h=dialog.ClientSize.Height,pad=dip(21),y=h-dip(56);
                title.SetBounds(pad,dip(10),w-dip(325),dip(37));
                searchLabel.SetBounds(w-pad-dip(251),dip(14),dip(42),dip(29));
                search.SetBounds(w-pad-dip(209),dip(15),dip(209),search.PreferredHeight);
                list.SetBounds(0,dip(58),w,Math.Max(dip(54),h-dip(210)));
                list.Columns[1].Width=Math.Max(dip(160),w-list.Columns[0].Width-list.Columns[2].Width-SystemInformation.VerticalScrollBarWidth-dip(2));
                statusLine.SetBounds(pad,h-dip(146),w-2*pad,dip(28));
                note.SetBounds(pad,h-dip(118),w-2*pad,dip(52));
                refresh.SetBounds(pad,y,dip(120),dip(36));
                outButton.SetBounds(w-pad-dip(262),y,dip(126),dip(36));
                inButton.SetBounds(w-pad-dip(126),y,dip(126),dip(36));
            };
            dialog.Resize+=delegate { layout(); };
            layout();
            var items=new List<AudioItem>();
            bool partial=false;
            Func<AudioItem> selected=()=>list.SelectedItems.Count==0 ? null : list.SelectedItems[0].Tag as AudioItem;
            Action hint=delegate {
                var item=selected();
                outButton.Kind=item==null ? ButtonLook.Soft : item.Flow==0 ? ButtonLook.Solid : ButtonLook.Link;
                inButton.Kind=item==null ? ButtonLook.Soft : item.Flow==1 ? ButtonLook.Solid : ButtonLook.Link;
                note.Text=item!=null ? DeviceHint(item.State) : items.Count==0 ? DeviceHint(0) : "选择一行，查看怎样让设备重新可用。";
            };
            Action display=delegate {
                var was=selected();
                var word=search.Text.Trim();
                var shown=items.Where(p=>word.Length==0 || p.Name.IndexOf(word,StringComparison.CurrentCultureIgnoreCase)>=0)
                    .GroupBy(p=>new { p.Flow,p.Name,p.State }).OrderBy(g=>g.Key.State==2 ? 0 : g.Key.State==8 ? 1 : 2)
                    .ThenBy(g=>g.Key.Flow).ThenBy(g=>g.Key.Name);
                list.BeginUpdate();
                try {
                    list.Items.Clear();
                    int index=0;
                    foreach(var g in shown) {
                        var p=g.First();
                        var label=p.Name+(g.Count()==1 ? "" : "  × "+g.Count());
                        var row=new ListViewItem(new[]{p.Flow==0 ? "输出" : "输入",label,StateText(p.State)}) {
                            Tag=p,ToolTipText=label+"\n"+DeviceHint(p.State),UseItemStyleForSubItems=false
                        };
                        row.SubItems[0].ForeColor=Theme.Muted;
                        row.SubItems[1].ForeColor=Theme.Ink;
                        row.SubItems[2].ForeColor=p.State==2 ? Theme.Warn : Theme.Muted;
                        if (was!=null && Same(was.Id,p.Id)) index=list.Items.Count;
                        list.Items.Add(row);
                    }
                    if (list.Items.Count>0) {
                        var chosen=list.Items[index];
                        chosen.Selected=true; chosen.Focused=true; chosen.EnsureVisible();
                    }
                } finally { list.EndUpdate(); }
                statusLine.Role=partial ? Tone.Warn : Tone.Muted;
                statusLine.Text=(list.Items.Count>0 ? list.Items.Count+" 项"+(items.Count>list.Items.Count && word.Length==0 ? "，同名记录已按类型和状态合并。" : "") :
                    word.Length>0 ? "没有名称匹配的设备。" : partial ? "暂时没有找到设备。" : "系统没有其他音频设备记录。")+
                    (partial ? "  部分设备信息无法读取。" : "");
                hint();
            };
            Action scan=null;
            scan=async delegate {
                if (busy) { again=true; return; }
                busy=true; refresh.Enabled=false; statusLine.Text="正在查找…";
                if (!refreshing) RequestRefresh();
                try {
                    bool failed=false;
                    var data=await Task.Run(()=>{
                        var found=new List<AudioItem>();
                        for (int f=0;f<2;f++) {
                            try { found.AddRange(audio.Inactive(f,()=>failed=true)); }
                            catch(Exception error) { if (!AudioCore.DeviceReadError(error)) throw; failed=true; }
                        }
                        foreach(var p in found)
                            if (String.IsNullOrWhiteSpace(p.Name) || p.Name==p.Id) p.Name=EndpointView.Name(p);
                        return found;
                    });
                    if (dialog.IsDisposed || !dialog.Visible) return;
                    items=data; partial=failed; display();
                } catch(Exception error) {
                    if (!dialog.IsDisposed) { statusLine.Text="读取失败。"+error.Message; statusLine.Role=Tone.Bad; }
                } finally {
                    busy=false;
                    if (!dialog.IsDisposed && dialog.Visible) {
                        refresh.Enabled=true;
                        if (again) { again=false; scan(); }
                    }
                }
            };
            list.SelectedIndexChanged+=delegate { hint(); };
            search.TextChanged+=delegate { if (!busy) display(); };
            refresh.Click+=delegate { scan(); };
            dialog.Shown+=delegate { search.Focus(); scan(); };
            dialog.Activated+=delegate { if (returned) { returned=false; scan(); } };
            dialog.KeyDown+=(o,e)=>{
                if (e.KeyCode==Keys.Escape) dialog.Close();
                else if (e.KeyCode==Keys.F5) scan();
                else if (e.KeyData==(Keys.Control|Keys.F)) { search.Focus(); search.SelectAll(); }
                else return;
                e.SuppressKeyPress=true;
            };
            dialog.ShowDialog(this);
        }
    }
}
