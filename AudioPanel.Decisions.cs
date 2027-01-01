using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

internal sealed partial class AudioPanel
{
    void UndoRoute(string source)
    {
        cycleRead=null;
        if (switching) throw new InvalidOperationException("请等当前设备切换完成。");
        var last = journal.LatestUndo();
        if (last == null) throw new InvalidOperationException("没有可以撤销的自动切换。");
        var result = DecisionRecord.Create(source,last.Candidates,"恢复切换前的默认角色","undone");
        try { audio.Restore(last); }
        catch (Exception e)
        {
            journal.Add(DecisionRecord.Create(source,last.Candidates,e.Message,"undo-failed"));
            throw;
        }
        StopLanding();
        watchUntil[0]=watchUntil[1]=0; checkRolesAt=Int64.MaxValue;
        actionRevision++; quietUntil = clock.ElapsedMilliseconds + 30000; defaultOut = last.Before[1];
        expectedOutputs = last.Before;
        if (last.InputBefore != null) { expectedInputs = last.InputBefore; defaultIn = expectedInputs[1]; }
        pendingRoute = null;
        awaitingStay=null;
        result.Scene = last.Scene; result.DeviceKey = last.DeviceKey; result.Related = last.Id;
        journal.Add(result);
        RollbackLevel(last.Target,last.Result=="prepared" ? last.Id : last.Related);
        bus.Publish(ScanReason.Refresh);
        ShowRoute(NameFor(defaultOut,0), defaultOut,false);
    }

    void ShowRoute(string name,string endpoint,bool canUndo,int flow=0)
    {
        if (RouteOverlay.FullScreen())
        {
            string undo=undoKey==Keys.None ? "从托盘菜单撤销" : UndoShortcut+" 撤销";
            tray.ShowBalloonTip(canUndo ? 5000 : 1200,"桌面音频",name + (canUndo ? " · "+undo : ""),ToolTipIcon.Info);
            return;
        }
        if (overlay != null) overlay.Dispose();
        int volume = -1;
        try { volume = audio.Level(endpoint); } catch (Exception) { }
        overlay = new RouteOverlay(name,volume,canUndo ? (Action)(() => Act(() => UndoRoute("屏幕提示"))) : null,"撤销",flow);
        overlay.Display();
    }

    // Scan reasons are stored by enum name; only the timeline translates them.
    static string SourceWord(string value)
    {
        switch (value)
        {
            case "Startup": return "启动";
            case "Added": return "设备接入";
            case "Removed": return "设备断开";
            case "State": return "端口状态变化";
            case "Default": return "默认设备变化";
            case "Property": return "设备属性变化";
            case "Poll": return "定时检查";
            case "Refresh": return "手动刷新";
            default: return value;
        }
    }
    static string SourceName(string value)
    {
        return String.Join("、",(value ?? "").Split(new[] { ", " },StringSplitOptions.RemoveEmptyEntries).Select(v => SourceWord(v)));
    }

    static string Outcome(string value)
    {
        switch (value)
        {
            case "tuned": return "调音";
            case "hint": return "仅提醒";
            case "offer": return "建议切换";
            case "scene": return "场景变化";
            case "connected": return "接入";
            case "removed": return "断开";
            case "corrected": return "手动纠正";
            case "input": return "输入变化";
            case "anomaly": return "设备异常";
            case "prepared": return "准备切换";
            case "role": return "通话变更";
            case "applied": return "已自动切换";
            case "manual": return "手动切换";
            case "skipped": return "保留原设备";
            case "failed": return "切换失败";
            case "undone": return "已撤销";
            case "undo-failed": return "撤销失败";
            default: return value;
        }
    }

    static bool RouteProblem(DecisionRecord r)
    {
        return r.Result=="failed" || r.Result=="undo-failed" || r.Result=="anomaly";
    }
    static bool MatchesView(DecisionRecord r,int filter)
    {
        if (filter==1) return r.Result=="manual" || r.Result=="applied" || r.Result=="input" || r.Result=="role" ||
            r.Result=="undone" || r.Result=="corrected" || RouteProblem(r);
        if (filter==2) return r.Result=="skipped";
        return filter==0 || RouteProblem(r);
    }
    static string RecordTitle(DecisionRecord r)
    {
        if (r.Result=="applied" && !ChoiceHistory.Automatic(r)) return "确认后切换";
        if (r.Result=="manual" && r.Source=="Windows") return "系统切换";
        return Outcome(r.Result);
    }
    static string RecordNote(DecisionRecord r)
    {
        if (r.Result=="skipped") {
            switch (r.ReasonCode) {
                case "virtual_monitor": return "虚拟线路正在使用";
                case "away": return "离开期间保留原设备";
                case "capture": return "正在录音";
                case "call": return "正在通话";
                case "quiet_period": return "刚刚切换或调整过音量";
            }
        }
        return r.Reason ?? "";
    }
    static string RecordDetails(DecisionRecord r)
    {
        var when=r.Utc.ToLocalTime().ToString("yyyy-MM-dd  HH:mm:ss");
        return when+"    "+RecordTitle(r)+(String.IsNullOrWhiteSpace(r.Scene) ? "" : "    "+r.Scene)+
            (String.IsNullOrWhiteSpace(r.Source) ? "" : "    "+SourceName(r.Source))+
            (r.LatencyMs.HasValue ? "    "+r.LatencyMs+" ms" : "")+
            (String.IsNullOrWhiteSpace(r.Candidates) ? "" : "\r\n"+r.Candidates);
    }

    void ShowDecisions()
    {
        var area=Screen.FromControl(this).WorkingArea;
        using (var dialog=new DpiWindow(this) {
            Text="切换记录", Icon=Icon, Font=Theme.Face(this,9.5f), AutoScaleMode=AutoScaleMode.None,
            ForeColor=Theme.Ink, BackColor=Theme.Window, KeyPreview=true, ShowInTaskbar=false,
            StartPosition=Visible ? FormStartPosition.CenterParent : FormStartPosition.CenterScreen,
            ClientSize=new Size(Math.Min(P(980),area.Width-P(40)),Math.Min(P(558),area.Height-P(60)))
        }) {
            Func<int,int> dip=n=>Theme.Px(dialog,n);
            dialog.MinimumSize=new Size(Math.Min(dialog.Width,dip(656)),Math.Min(dialog.Height,dip(380)));
            var list=new DetailTable(dialog,"最近 30 天的切换记录");
            dialog.Controls.Add(list);
            list.Columns.Add("时间",dip(140)); list.Columns.Add("结果",dip(125)); list.Columns.Add("设备");
            list.Columns.Add("原因"); list.Columns.Add("场景",dip(78));
            var totals=Cap(dialog,"",9.5f,false,Tone.Muted);
            var summaryText=Cap(dialog,"",9.5f,false,Tone.Ink);
            var empty=Cap(dialog,"",10f,false,Tone.Muted);
            empty.Align=ContentAlignment.MiddleCenter;
            empty.BackColor=Theme.Surface;
            empty.BringToFront();
            var filters=new[]{"全部记录","设备切换","保留原设备","异常与失败"};
            int filter=0;
            var pick=new PillButton { Kind=ButtonLook.Menu, Text=filters[0], AccessibleName="筛选切换记录" };
            dialog.Controls.Add(pick);
            PillButton inspect=null,undo=null;
            bool filling=false;
            Action selected=delegate {
                if (filling) return;
                var row=list.SelectedItems.Count>0 ? list.SelectedItems[0].Tag as DecisionRecord : null;
                inspect.Enabled=row!=null;
                summaryText.Text=row==null ? "" : RecordDetails(row).Replace("\r\n","    ");
            };
            list.SelectedIndexChanged+=delegate { selected(); };
            Action refresh=delegate {
                var records=journal.Records();
                var history=new ChoiceHistory(records,DateTime.UtcNow);
                var week=history.Rows.Where(r=>r.Utc.ToUniversalTime()>=history.Now.AddDays(-7)).ToList();
                var auto=week.Where(ChoiceHistory.Automatic).ToList();
                int corrected=auto.Count(history.Corrected);
                int kept=auto.Count(r=>history.Settled(r) && !history.Corrected(r));
                int confirms=week.Count(r=>r.Result=="applied" && !ChoiceHistory.Automatic(r));
                int protection=week.Count(r=>r.Result=="skipped");
                totals.Text="近 7 天    自动切换 "+auto.Count+" 次    确认后切换 "+confirms+" 次    保留原设备 "+protection+" 次"+
                    (auto.Count==0 ? "" : "    保持 30 秒 "+kept+" 次    撤销或改选 "+corrected+" 次");
                undo.Enabled=DecisionJournal.UndoCandidate(records)!=null;
                string prior=list.SelectedItems.Count==0 ? null : ((DecisionRecord)list.SelectedItems[0].Tag).Id;
                int top=list.Items.Count==0 || !list.IsHandleCreated || list.TopItem==null ? 0 : list.TopItem.Index;
                int index=0;
                filling=true;
                list.BeginUpdate();
                try {
                    list.Items.Clear();
                    foreach (var r in Enumerable.Reverse(records).Where(r=>MatchesView(r,filter))) {
                        var item=new ListViewItem(new[]{ r.Utc.ToLocalTime().ToString("MM-dd  HH:mm:ss"),RecordTitle(r),
                            r.Candidates ?? "",RecordNote(r),r.Scene ?? "" }) {
                            Tag=r,ToolTipText=RecordDetails(r)+"\r\n"+r.Reason,UseItemStyleForSubItems=false
                        };
                        foreach (ListViewItem.ListViewSubItem cell in item.SubItems) cell.ForeColor=Theme.Ink;
                        item.SubItems[0].ForeColor=item.SubItems[4].ForeColor=Theme.Muted;
                        if (RouteProblem(r)) item.SubItems[1].ForeColor=Theme.Bad;
                        if (r.Id==prior) index=list.Items.Count;
                        list.Items.Add(item);
                    }
                    if (list.Items.Count>0) {
                        list.Items[index].Selected=true; list.Items[index].Focused=true;
                    }
                } finally { list.EndUpdate(); filling=false; }
                if (index>0 && top>0) list.TopItem=list.Items[Math.Min(top,list.Items.Count-1)];
                empty.Text=filter==0 ? "近 30 天没有切换记录" : "近 30 天没有这类记录";
                empty.Visible=list.Items.Count==0;
                selected();
            };
            pick.Click+=delegate {
                ThemedMenu.Choose(pick,filters,filter,n=>{
                    filter=n; pick.Text=filters[n]; list.SelectedIndices.Clear(); refresh();
                    if (list.Items.Count>0) list.Items[0].EnsureVisible();
                });
            };
            Func<string,ButtonLook,Action,PillButton> add=(label,style,action)=>{
                var button=new PillButton { Kind=style,Text=label,AccessibleName=label };
                button.Click+=delegate {
                    try { action(); }
                    catch(Exception e) { MessageBox.Show(dialog,e.Message,"切换记录",MessageBoxButtons.OK,MessageBoxIcon.Warning); }
                };
                dialog.Controls.Add(button);
                return button;
            };
            undo=add("撤销自动切换",ButtonLook.Ghost,()=>UndoRoute("切换记录"));
            undo.AccessibleDescription="撤销最近一次可恢复的自动切换，与选中的记录无关";
            inspect=add("查看详情",ButtonLook.Soft,delegate {
                if (list.SelectedItems.Count==0) return;
                var record=list.SelectedItems[0].Tag as DecisionRecord;
                string heading=RecordDetails(record)+"\n\n";
                string stay=record.ObservedSeconds.HasValue ? (record.ObservedSeconds>=30 ?
                    "\n已在 "+record.ObservedSeconds+" 秒后再次确认默认输出" : "\n尚无满 30 秒的复核记录") : "";
                if (record.Evidence==null) { MessageBox.Show(dialog,heading+record.Reason+stay,"切换详情"); return; }
                string replay = record.Evidence.Explain()+stay;
                if (record.Evidence.Ranked != null)
                {
                    var e = record.Evidence;
                    replay += "\n\n活动播放会话 " + e.Sessions + " · 积极度 " + e.Sensitivity + "%";
                    foreach (var p in e.Ranked.Where(p => p != null))
                        replay += "\n" + p.Name + " · L" + p.Level + " · 偏好 " + p.Preference + " · 场景适配 " + p.SceneFit(e.Scene) +
                            (p.Recent ? " · 新接入" : "") + (p.Stereo ? " · 多声道" : "") + (p.RestoreStereo ? " · 避免蓝牙免提" : "") + " · 总分 " + p.Score(e) + (p.Presence==null ? "" : " · "+p.Presence);
                    if (e.ModelVersion>0) {
                        var best=e.Winner();
                        var incumbent=e.Ranked.FirstOrDefault(p=>p!=null && Same(p.Id,e.DefaultOutput));
                        if (best!=null && !Same(best.Id,e.DefaultOutput)) {
                            int lead=best.Score(e)-(incumbent==null ? 0 : incumbent.Score(e));
                            replay+="\n相对当前输出领先 "+lead+" 分，所需优势 "+(4+(100-e.Sensitivity)/4)+" 分"+
                                " · 胜出设备保留 "+best.Kept+" 次，纠正 "+best.Corrected+" 次，反馈修正 "+best.FeedbackOffset+" 分";
                        }
                        if (e.PresenceEvidence!=null) replay+="\n"+String.Join("\n",e.PresenceEvidence);
                    }
                    if (record.InputAfter != null) replay += "\n" + record.Reason;
                }
                if (record.ReasonCode != null) replay += "\n原因码 " + record.ReasonCode;
                var t = record.Timing;
                if (t != null) replay += "\n距通知（ms） · 开始扫描 " + t.ScanStartMs + " · 完成扫描 " + t.ScanEndMs +
                    " · 决策 " + t.DecisionMs + " · 写入 " + (t.WriteMs.HasValue ? t.WriteMs.ToString() : "—") +
                    " · 读回 " + (t.ReadbackMs.HasValue ? t.ReadbackMs.ToString() : "—");
                MessageBox.Show(dialog,heading+replay,"切换详情");
            });
            list.ItemActivate+=delegate { inspect.PerformClick(); };
            var save=add("导出…",ButtonLook.Link,delegate {
                using (var file=new SaveFileDialog { Filter="JSON 文件|*.json",FileName="DeskAudio-decisions.json" })
                    if (file.ShowDialog(dialog)==DialogResult.OK) journal.Export(file.FileName);
            });
            var import=add("导入…",ButtonLook.Link,delegate {
                using (var file=new OpenFileDialog { Filter="JSON 文件|*.json" })
                    if (file.ShowDialog(dialog)==DialogResult.OK) journal.Import(file.FileName);
            });
            var clear=add("清除记录…",ButtonLook.Link,delegate {
                if (MessageBox.Show(dialog,"清除本机的切换记录和撤销历史？","切换记录",MessageBoxButtons.OKCancel,
                    MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)==DialogResult.OK) journal.Clear();
            });
            Action layout=delegate {
                int w=dialog.ClientSize.Width,h=dialog.ClientSize.Height,x=dip(18);
                pick.SetBounds(x,dip(12),dip(152),dip(34));
                totals.SetBounds(pick.Right+dip(18),dip(12),Math.Max(0,w-pick.Right-dip(34)),dip(34));
                list.SetBounds(0,dip(58),w,Math.Max(0,h-dip(154)));
                int free=w-list.Columns[0].Width-list.Columns[1].Width-list.Columns[4].Width-SystemInformation.VerticalScrollBarWidth-dip(2);
                list.Columns[2].Width=Math.Max(dip(120),free*2/5); list.Columns[3].Width=Math.Max(dip(126),free-list.Columns[2].Width);
                empty.SetBounds(0,list.Top+dip(35),w,Math.Max(0,list.Height-dip(40)));
                summaryText.SetBounds(x,h-dip(93),w-2*x,dip(34));
                int y=h-dip(51),bh=dip(34);
                inspect.SetBounds(x,y,dip(108),bh);
                undo.SetBounds(inspect.Right+dip(10),y,dip(142),bh);
                clear.SetBounds(w-x-dip(100),y,dip(100),bh);
                import.SetBounds(clear.Left-dip(82),y,dip(78),bh);
                save.SetBounds(import.Left-dip(80),y,dip(78),bh);
            };
            dialog.Resize+=delegate { layout(); };
            dialog.KeyDown+=(o,e)=>{ if (e.KeyCode==Keys.Escape) { dialog.Close(); e.Handled=true; } };
            layout();
            try { refresh(); }
            catch(Exception error) { inspect.Enabled=undo.Enabled=false; empty.Visible=true; empty.Text="无法读取记录。"+error.Message; }
            bool queued = false;
            Action onChange = delegate {
                if (queued || dialog.IsDisposed || !dialog.IsHandleCreated) return;
                queued = true;
                dialog.BeginInvoke((Action)delegate {
                    queued = false;
                    if (dialog.IsDisposed || !dialog.Visible) return;
                    try { refresh(); } catch (Exception error) { Fail(error.Message); }
                });
            };
            journal.Changed += onChange;
            try { dialog.ShowDialog(Visible ? this : null); }
            finally { journal.Changed -= onChange; }
        }
    }
}
