using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace LogiOffline
{
    internal sealed partial class PanelView
    {
        // 草稿只在窗口内存在。用设备及接收器身份区分，避免两个同型号设备共享输入。
        sealed class Draft
        {
            public readonly OnboardProfile Source;
            public string[] Fields;
            public int Default;
            public string RestoreLabel;
            public bool Dirty => Default!=Source.DefaultIndex ||
                !Fields.SequenceEqual(Source.Levels.Select(n=>n.ToString()));
            public Draft(OnboardProfile p) {
                Source=p;
                Fields=p.Levels.Select(n=>n.ToString()).ToArray();
                Default=p.DefaultIndex;
            }
        }
        readonly Dictionary<string,Draft> edits=new Dictionary<string,Draft>();
        static string EditKey(Receiver receiver,WirelessDevice d)=>receiver.Identity+"/"+d.Identity;
        internal bool HasEdits => edits.Values.Any(e=>e.Dirty);
        bool HasDraft(Receiver r,WirelessDevice d) => edits.TryGetValue(EditKey(r,d),out var edit) && edit.Dirty;
        Button Compact(string text,string style="Secondary") {
            var b=ButtonOf(text,style);
            b.Padding=new Thickness(12,6,12,6);
            b.FontSize=14;
            return b;
        }
        void RenderDpi(StackPanel section,Receiver r,WirelessDevice d) {
            var body=new StackPanel();
            section.Children.Add(new Border{Background=Color("Panel"),CornerRadius=new CornerRadius(10),
                Margin=new Thickness(0,14,0,0),Padding=new Thickness(15,13,15,14),Child=body});
            DrawDpi(body,r,d);
        }
        void DrawDpi(StackPanel body,Receiver r,WirelessDevice d) {
            body.Children.Clear();
            var board=d.Board;
            var p=board?.Selected;
            var levels=p?.Levels ?? Array.Empty<int>();
            var dpi=d.Dpi;
            var top=Columns(0,0,-1,0);
            Place(top,Label("当前",14,Muted),0);
            var current=Label(dpi.Current+" DPI",22,Color("Ink"),true);
            current.Margin=new Thickness(8,0,15,0);
            Place(top,current,1);
            var choices=new Button[levels.Length];
            var stages=Columns(-1,-1,-1,-1,-1);
            if(board!=null) {
                var key=EditKey(r,d);
                if(edits.TryGetValue(key,out var draft)) {
                    DrawEditor(body,r,d,key,draft);
                    return;
                }
                string extra=board.Profiles.Count>1 ? "配置 "+p.Number+"  ·  ":"";
                Place(top,Label(extra+(board.Mode==1?"上电默认 ":"板载默认 ")+levels[p.DefaultIndex]+" DPI",14,Muted),2);
                var edit=Compact("编辑档位");
                edit.Click+=(s,e)=>{ edits[key]=new Draft(p); Render(); };
                Place(top,edit,3);
            }
            body.Children.Add(top);
            if(levels.Length>0) {
                stages.Margin=new Thickness(-4,11,-4,0);
                body.Children.Add(stages);
            }

            var row=Columns(0,102,-1,0);
            row.Margin=new Thickness(0,13,0,0);
            body.Children.Add(row);
            var caption=Label("目标 DPI",15,Color("Ink"),true);
            caption.Margin=new Thickness(0,0,11,0);
            Place(row,caption,0);
            var input=new TextBox{MaxLength=5,Text=dpi.Current.ToString(),FontSize=17,FontWeight=FontWeights.SemiBold,
                VerticalContentAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center,
                BorderThickness=new Thickness(0),Foreground=Color("Ink")};
            AutomationProperties.SetName(input,"输入目标 DPI");
            var box=new Border{Height=37,BorderBrush=Color("Rule"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),
                Padding=new Thickness(4,2,4,2),Background=Brushes.White,Child=input};
            Place(row,box,1);
            var values=dpi.Values;
            string range=values.First()+"–"+values.Last()+(dpi.Step>0?"  ·  步长 "+dpi.Step:"");
            var hint=Label(range,13,Muted);
            hint.Margin=new Thickness(12,0,6,0);
            Place(row,hint,2);
            var apply=ButtonOf("确认应用","Action");
            apply.Padding=new Thickness(15,7,15,7);
            apply.ToolTip="应用后可试用 "+TrialSeconds+" 秒，超时自动还原";
            Place(row,apply,3);

            // 两种输入只编辑同一个目标。实机当前值和板载记录在确认前都保持不变。
            int target=dpi.Current,selected=board?.CurrentStage ?? -1;
            void UpdateTarget(int clicked=-1) {
                bool valid=int.TryParse(input.Text,NumberStyles.None,CultureInfo.InvariantCulture,out target)
                    && Array.IndexOf(values,target)>=0;
                selected=clicked>=0 ? clicked : target==dpi.Current ? board?.CurrentStage ?? -1 : Array.IndexOf(levels,target);
                bool changed=valid && (target!=dpi.Current || (clicked>=0 && clicked!=board.CurrentStage));
                apply.IsEnabled=changed;
                for(int i=0;i<choices.Length;i++) {
                    string style=i!=selected ? "DpiChoice" : changed ? "PendingDpi" : "Action";
                    choices[i].Style=(Style)Window.FindResource(style);
                }
                hint.Text=valid ? range : "可用 "+values.OrderBy(v=>Math.Abs(v-target)).First()+" DPI";
                hint.Foreground=valid ? Muted : ErrorColor;
                box.BorderBrush=!valid ? ErrorColor : input.IsKeyboardFocused ? Color("Accent") : Color("Rule");
            }
            for(int i=0;i<levels.Length;i++){
                int which=i;
                var stage=choices[i]=ButtonOf(levels[i].ToString(),"DpiChoice");
                stage.FontSize=17;
                stage.Padding=new Thickness(2,7,2,7);
                stage.Margin=new Thickness(4,0,4,0);
                string name="第 "+(i+1)+" 档，"+levels[i]+" DPI"+(i==p.DefaultIndex?"，上电默认":"");
                stage.ToolTip=name+"，选中后点击确认应用";
                AutomationProperties.SetName(stage,"选择"+name);
                stage.Click+=(s,e)=>{
                    input.Text=levels[which].ToString();
                    UpdateTarget(which);
                };
                Place(stages,stage,i);
            }
            input.TextChanged+=(s,e)=>UpdateTarget();
            input.GotKeyboardFocus+=(s,e)=>{input.SelectAll(); UpdateTarget();};
            input.LostKeyboardFocus+=(s,e)=>UpdateTarget();
            UpdateTarget();
            apply.Click+=async(s,e)=>{
                if(!apply.IsEnabled || busy || r!=Selected || pairArea.Visibility==Visibility.Visible) return;
                SetBusy(true);
                current.Text="应用中…";
                string error=null;
                try {
                    int actual=await TryDpiAsync(r,d,target,selected);
                    if(board!=null) {
                        if(actual==target) board.CurrentStage=selected;
                        else if(actual!=dpi.Current) board.CurrentStage=Array.IndexOf(levels,actual);
                    }
                    dpi.Current=actual;
                } catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is TimeoutException ||
                                           ex is UnauthorizedAccessException || ex is ArgumentException) {
                    error=ex.Message;
                } finally { SetBusy(false); }
                if(error!=null) { await RefreshAsync(error,true); return; }
                DrawDpi(body,r,d);
                ShowReceiverStatus(r);
            };
        }

        void DrawEditor(StackPanel body,Receiver r,WirelessDevice d,string key,Draft draft) {
            var board=d.Board;
            var dpi=d.Dpi;
            var source=draft.Source;
            var p=board.Profiles.SingleOrDefault(x=>x.Sector==source.Sector);
            bool stale=p==null || !p.Original.SequenceEqual(source.Original);
            var heading=Columns(0,0,-1,0);
            Place(heading,Label("板载档位",17,Color("Ink"),true),0);
            var picker=new ComboBox{ItemsSource=board.Profiles,SelectedItem=p,MinWidth=76,Margin=new Thickness(9,0,0,0),
                VerticalContentAlignment=VerticalAlignment.Center,Visibility=board.Profiles.Count>1?Visibility.Visible:Visibility.Collapsed};
            AutomationProperties.SetName(picker,"要编辑的板载配置");
            Place(heading,picker,1);
            var ranges=Label(dpi.Values.First()+"–"+dpi.Values.Last()+" DPI"+(dpi.Step==0?"":"  ·  步长 "+dpi.Step),13,Muted);
            ranges.Margin=new Thickness(12,0,5,0);
            Place(heading,ranges,2);
            var restore=Compact("恢复上次");
            restore.ToolTip="先预览上次备份的 DPI 档位和默认档";
            Place(heading,restore,3);
            body.Children.Add(heading);
            var grid=Columns(-1,-1,-1,-1,-1);
            grid.Margin=new Thickness(-4,9,-4,0);
            body.Children.Add(grid);
            var fields=new TextBox[OnboardProfile.StageCount];
            var radios=new RadioButton[fields.Length];
            var frames=new Border[fields.Length];
            var groupName="DefaultDpi"+d.Slot;
            for(int i=0;i<fields.Length;i++){
                var cell=new StackPanel{Margin=new Thickness(4,0,4,0)};
                string title="第 "+(i+1)+" 档";
                var radio=radios[i]=new RadioButton{GroupName=groupName,Content=title,IsChecked=draft.Default==i,FontSize=14,
                    Style=(Style)Window.FindResource("StageChoice"),HorizontalAlignment=HorizontalAlignment.Stretch};
                AutomationProperties.SetName(radio,"设"+title+"为默认档");
                var field=fields[i]=new TextBox { FontWeight=FontWeights.SemiBold,FontSize=18,TextAlignment=TextAlignment.Center,
                    VerticalContentAlignment=VerticalAlignment.Center,Background=Brushes.White,Foreground=Color("Ink"),
                    BorderThickness=new Thickness(0),MaxLength=5,Text=draft.Fields[i] };
                AutomationProperties.SetName(field,"板载"+title+" DPI");
                var frame=frames[i]=new Border {BorderBrush=Color("Rule"),BorderThickness=new Thickness(1),Background=Brushes.White,
                    Height=38,CornerRadius=new CornerRadius(6),Padding=new Thickness(4,1,4,1),Child=field};
                cell.Children.Add(radio);
                cell.Children.Add(frame);
                Place(grid,cell,i);
            }
            var foot=Columns(-1,0,0);
            foot.Margin=new Thickness(0,12,0,0);
            var summary=Label("",14,Color("Accent"),true);
            summary.Margin=new Thickness(0,0,8,0);
            Place(foot,summary,0);
            var cancelEdit=Compact("取消编辑");
            cancelEdit.Margin=new Thickness(0,0,8,0);
            Place(foot,cancelEdit,1);
            var save=Compact("写入鼠标","Action");
            Place(foot,save,2);
            body.Children.Add(foot);
            var origin=Label(draft.RestoreLabel??"",14,Muted);
            origin.Margin=new Thickness(0,9,0,0);
            origin.Visibility=draft.RestoreLabel==null?Visibility.Collapsed:Visibility.Visible;
            body.Children.Add(origin);
            var choices=new int[fields.Length];
            Action validate=()=>{
                int selected=Array.FindIndex(radios,radio=>radio.IsChecked==true);
                draft.Default=selected;
                int wrong=-1;
                for(int i=0;i<fields.Length;i++){
                    draft.Fields[i]=fields[i].Text;
                    bool legal=int.TryParse(fields[i].Text,NumberStyles.None,CultureInfo.InvariantCulture,out choices[i])
                            && Array.IndexOf(dpi.Values,choices[i])>=0;
                    if(!legal && wrong<0) wrong=i;
                    frames[i].BorderBrush=!legal?ErrorColor : (fields[i].IsKeyboardFocused || i==selected?Color("Accent"):Color("Rule"));
                    frames[i].BorderThickness=new Thickness(i==selected?2:1);
                }
                bool dirty=draft.Dirty;
                bool switching=board.Mode!=1 || board.Active!=source.Sector;
                bool valid=!stale && wrong<0 && selected>=0;
                save.IsEnabled=valid && (dirty || switching);
                restore.IsEnabled=picker.IsEnabled=!dirty && !stale;
                summary.Foreground=valid?Color("Accent"):ErrorColor;
                if(stale) summary.Text="设备配置已变化，请取消编辑后重新核对。";
                else if(wrong>=0) {
                    int nearest=dpi.Values.OrderBy(v=>Math.Abs(v-choices[wrong])).First();
                    summary.Text="第 "+(wrong+1)+" 档无效，可用 "+nearest+" DPI。";
                } else if(selected<0) summary.Text="请选择默认档。";
                else summary.Text="默认第 "+(selected+1)+" 档  ·  "+choices[selected]+" DPI"+(dirty?"  ·  未写入":"");
                save.Content=switching && !dirty?"启用板载配置":"写入鼠标";
            };
            foreach(var radio in radios) radio.Checked+=(s,e)=>validate();
            foreach(var field in fields) {
                StepKeys(field,dpi);
                field.TextChanged+=(s,e)=>validate();
                field.GotKeyboardFocus+=(s,e)=>{ field.SelectAll(); validate(); };
                field.LostKeyboardFocus+=(s,e)=>validate();
                field.PreviewKeyDown+=(s,e)=>{ if(e.Key==Key.Enter){e.Handled=true;field.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next));} };
            }
            cancelEdit.Click+=(s,e)=>{edits.Remove(key); Render();};
            picker.SelectionChanged+=(s,e)=>{
                if(picker.SelectedItem is OnboardProfile picked && picked!=p && !draft.Dirty){
                    edits[key]=new Draft(picked);
                    Render();
                }
            };
            restore.Click+=(s,e)=>{
                if(draft.Dirty || stale) return;
                try {
                    var backup=Onboard.Previous(r,d,p,out bool legacy,out DateTime when);
                    if(backup.DefaultIndex==p.DefaultIndex && backup.Levels.SequenceEqual(p.Levels)) {
                        ShowStatus("上次备份与当前档位相同，无需写入。");
                        return;
                    }
                    draft.Fields=backup.Levels.Select(v=>v.ToString()).ToArray();
                    draft.Default=backup.DefaultIndex;
                    draft.RestoreLabel="备份预览  "+when.ToString("yyyy-MM-dd HH:mm")+(legacy?"  ·  旧版仅匹配型号，请核对设备。":"");
                    Render();
                } catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException) {
                    ShowStatus(ex.Message,true);
                }
            };
            save.Click+=async(s,e)=>{
                if(busy || r!=Selected) return;
                validate();
                if(!save.IsEnabled) return;
                int index=draft.Default;
                var values=(int[])choices.Clone();
                string message=d.Name+"  ·  板载配置 "+p.Number+
                    "\n\n档位    "+string.Join(" / ",values)+" DPI\n默认    第 "+(index+1)+" 档，"+values[index]+" DPI";
                if(draft.RestoreLabel!=null) message+="\n\n"+draft.RestoreLabel;
                if(board.Mode!=1) message+="\n\n启用板载模式后，按键和灯光也会使用鼠标内的设置。";
                message+="\n\n写入期间请勿关闭鼠标或拔下接收器。";
                if(MessageBox.Show(Window,message,"确认保存并启用板载配置",MessageBoxButton.OKCancel,
                    MessageBoxImage.Information,MessageBoxResult.Cancel)!=MessageBoxResult.OK) return;
                await ChangeAsync("正在保存并回读板载配置，请保持鼠标连接…",
                    ()=>Onboard.Save(r,d,p,values,index),()=>edits.Remove(key));
            };
            validate();
        }
    }
}
