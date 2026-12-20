using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
using System.Windows.Threading;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace LogiOffline
{
    internal static class SurfaceChecks
    {
        static IEnumerable<T> Children<T>(DependencyObject root) where T:DependencyObject {
            int count=VisualTreeHelper.GetChildrenCount(root);
            for(int i=0;i<count;i++){
                var child=VisualTreeHelper.GetChild(root,i);
                if(child is T element) yield return element;
                foreach(var nested in Children<T>(child)) yield return nested;
            }
        }
        static void Require(bool valid,string message) {
            if(!valid) throw new InvalidOperationException(message);
        }
        static void Layout(Grid body,int width=826){
            body.Measure(new Size(width,702));
            int height=Math.Max(332,(int)Math.Ceiling(body.DesiredSize.Height));
            body.Arrange(new Rect(0,0,width,height));
            body.UpdateLayout();
        }
        static void Snapshot(Grid body,string name,int width=826) {
            Layout(body,width);
            int height=(int)Math.Ceiling(body.ActualHeight);
            var bitmap=new RenderTargetBitmap(width,height,96,96,PixelFormats.Pbgra32);
            bitmap.Render(body);
            var encoder=new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using(var file=File.Create(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,name+".png"))) encoder.Save(file);
        }

        static void CheckEditor(PanelView ui,Receiver[] receivers,int i,WirelessDevice mouse,bool render) {
            var body=(Grid)ui.Window.Content;
            var ports=(ListBox)ui.Window.FindName("Ports");
            var devices=(StackPanel)ui.Window.FindName("Devices");
            var r=receivers[i];
            var profile=mouse.Board.Selected;
            var name="receiver-"+r.Port.Code;
            Button Button(string caption) => Children<Button>(devices).First(b=>b.Content as string==caption);
            void Click(string caption) {
                var b=Button(caption);
                Require(b.IsEnabled,caption+" 应当可用");
                b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Layout(body);
            }
            TextBox[] Inputs() => Children<TextBox>(devices).Where(t=>AutomationProperties.GetName(t).StartsWith("板载")).ToArray();
            var quick=Children<Button>(devices).Where(b=>AutomationProperties.GetName(b).StartsWith("选择第")).Take(5).ToArray();
            Require(quick.All(b=>b.IsEnabled) && quick.Select(b=>int.Parse(b.Content.ToString())).SequenceEqual(profile.Levels),
                "预设与硬件不符");
            var card=(StackPanel)((Grid)quick[0].Parent).Parent;
            var field=Children<TextBox>(card).Single();
            var apply=Children<Button>(card).Single(b=>b.Content as string=="确认应用");
            var action=(Style)ui.Window.FindResource("Action");
            var pending=(Style)ui.Window.FindResource("PendingDpi");
            int active=mouse.Board.CurrentStage;
            int original=mouse.Dpi.Current;
            bool Unchanged()=>mouse.Dpi.Current==original && mouse.Board.CurrentStage==active &&
                Children<TextBlock>(card).Any(t=>t.Text==original+" DPI") &&
                ((Border)ui.Window.FindName("DpiTrial")).Visibility==Visibility.Collapsed;
            Require(Unchanged() && quick.Count(b=>b.Style==action)==(active<0?0:1) &&
                (active<0 || quick[active].Style==action) && field.Text==original.ToString() && !apply.IsEnabled,
                "初始选中项与当前 DPI 不一致");
            Require(Children<TextBlock>(card).Any(t=>t.Text.EndsWith((mouse.Board.Mode==1?"上电默认 ":"板载默认 ")+profile.Levels[profile.DefaultIndex]+" DPI")),
                "上电默认值显示错误");
            int alternate=Array.FindIndex(profile.Levels,v=>v!=original);
            for(int n=0;n<quick.Length;n++) {
                quick[n].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                Layout(body);
                Require(Unchanged() && field.Text==profile.Levels[n].ToString() && apply.IsEnabled==(n!=active) &&
                    quick[n].Style==(n==active?action:pending) && ports.IsEnabled,"预设选择未等待确认或目标值错误");
                if(render && n==alternate) Snapshot(body,name+"-pending");
            }
            int manual=mouse.Dpi.Values.Where(v=>!profile.Levels.Contains(v) && v!=original)
                .OrderBy(v=>Math.Abs(v-original)).FirstOrDefault();
            if(manual>0) {
                field.Text=manual.ToString();
                Require(Unchanged() && apply.IsEnabled && quick.All(b=>b.Style!=pending && b.Style!=action),
                    "手动输入改变了实机读数或未清除待选档位");
                if(render) Snapshot(body,name+"-custom",740);
            }
            field.Text="0";
            Require(!apply.IsEnabled && Unchanged(),"无效值可提交");
            if(active>=0) quick[active].RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
            else field.Text=original.ToString();
            Require(Unchanged() && !apply.IsEnabled && field.Text==original.ToString() && !ui.HasEdits,
                "重选当前值未清除待应用修改");
            using(var io=new Protocol(r.Port)) {
                Devices.Recheck(io,r);
                Require(DpiOptions.Query(io,mouse.Slot).Current==original,"确认之前实际 DPI 已改变");
            }
            Console.WriteLine("All five presets and typed input wait for confirmation. Sensor readback unchanged.");
            // 只验证确认界面的两种选择，不调用设备写入。使用实机的可选档位及当前值。
            var nextValue=profile.Levels.FirstOrDefault(v=>v!=mouse.Dpi.Current);
            if(nextValue!=0) {
                foreach(bool keep in new[]{true,false}) {
                    var decision=ui.ConfirmDpiAsync(nextValue,mouse.Dpi.Current);
                    Layout(body);
                    Require(((Border)ui.Window.FindName("DpiTrial")).Visibility==Visibility.Visible &&
                        ((TextBlock)ui.Window.FindName("TrialTitle")).Text.Contains(nextValue+" DPI") &&
                        ((TextBlock)ui.Window.FindName("Countdown")).Text.Contains(mouse.Dpi.Current+" DPI"),
                        "确认界面未正确显示试用值及原值");
                    var choice=(Button)ui.Window.FindName(keep?"KeepDpi":"RevertDpi");
                    choice.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    Dispatcher.CurrentDispatcher.Invoke(new Action(()=>{}),DispatcherPriority.Background);
                    Require(decision.IsCompleted && decision.GetAwaiter().GetResult()==keep &&
                        ((Border)ui.Window.FindName("DpiTrial")).Visibility==Visibility.Collapsed,
                        "保留或立即还原操作未正常结束");
                }
                Console.WriteLine("Checked keep and revert controls without changing sensor DPI.");
            }
            Click("编辑档位");
            var inputs=Inputs();
            var radios=Children<RadioButton>(devices).ToArray();
            Require(inputs.Length==5 && radios.Length==5 && inputs.Select(t=>int.Parse(t.Text)).SequenceEqual(profile.Levels)
                && radios[profile.DefaultIndex].IsChecked==true,"五档或默认档不一致");
            int other=(profile.DefaultIndex+1)%5;
            radios[other].IsChecked=true;
            Require(Button("写入鼠标").IsEnabled && ui.HasEdits && !Button("恢复上次").IsEnabled,"默认档编辑保护错误");
            inputs[other].Text="0";
            Require(!Button("写入鼠标").IsEnabled,"非法数值可写入");
            var dpi=mouse.Dpi;
            int next=dpi.Advance(profile.Levels[profile.DefaultIndex],1);
            inputs[other].Text=next.ToString();
            Require(Button("写入鼠标").IsEnabled,"合法档位不可提交");
            if(receivers.Length>1){
                ports.SelectedIndex=(i+1)%receivers.Length;
                Require(ui.HasEdits,"离开接收器后丢失草稿");
                ports.SelectedIndex=i;
                Layout(body);
                Require(Inputs()[other].Text==next.ToString(),"切回没有恢复编辑");
            }
            var again=Devices.Scan();
            ui.Display(again,r.Port.Key);
            Layout(body);
            Require(Inputs()[other].Text==next.ToString() && Children<RadioButton>(devices).ElementAt(other).IsChecked==true &&
                ui.HasEdits && Button("写入鼠标").IsEnabled,"重新实机读取后草稿丢失或被隐藏");
            if(render) Snapshot(body,name+"-edit",740);
            Click("取消编辑");
            Require(!ui.HasEdits && Inputs().Length==0,"取消编辑后还留有草稿");
            Click("编辑档位");
            Require(Inputs().Select(t=>int.Parse(t.Text)).SequenceEqual(profile.Levels),"撤销后档位错误");
            OnboardProfile backup;
            try { backup=Onboard.Previous(r,mouse,profile,out _,out _); }
            catch(IOException e){ Console.WriteLine("No usable backup: "+e.Message); backup=null; }
            if(backup!=null){
                Click("恢复上次");
                bool differs=backup.DefaultIndex!=profile.DefaultIndex || !backup.Levels.SequenceEqual(profile.Levels);
                Require(Inputs().Select(t=>int.Parse(t.Text)).SequenceEqual(backup.Levels) &&
                        Children<RadioButton>(devices).ElementAt(backup.DefaultIndex).IsChecked==true && ui.HasEdits==differs,"恢复预览错误");
                var restored=profile.Encode(backup.Levels,backup.DefaultIndex,dpi);
                OnboardProfile.Check(restored);
                for(int k=0;k<restored.Length-2;k++){
                    if(k!=1 && (k<3 || k>12)) Require(restored[k]==profile.Original[k],"恢复改变了非 DPI 字段");
                }
                if(render) Snapshot(body,name+"-restore");
                Console.WriteLine("Real backup read and DPI-only preview checked; no commit.");
            }
            Click("取消编辑");
            Require(!ui.HasEdits,"恢复取消失败");
            Console.WriteLine("Checked DPI values, default, invalid input, unsaved edits across receivers and full rescan.");
        }

        public static void Run(Receiver[] detected,bool render) {
            var app=new Application();
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
            var ui=new PanelView();
            var body=(Grid)ui.Window.Content;
            body.Background=Brushes.White;
            var devices=(StackPanel)ui.Window.FindName("Devices");
            var ports=(ListBox)ui.Window.FindName("Ports");
            ui.Display(detected);
            int editors=0;
            for(int i=0;i<detected.Length;i++){
                ports.SelectedIndex=i;
                Layout(body);
                var r=detected[i];
                if(render) Snapshot(body,"receiver-"+r.Port.Code);
                var entries=Children<TextBox>(devices).Where(t=>AutomationProperties.GetName(t)=="输入目标 DPI").ToArray();
                var mice=r.Devices.Where(v=>v.Dpi!=null).ToArray();
                Require(entries.Length==mice.Length,"自定义 DPI 输入框数量不一致");
                Require(!Children<Slider>(devices).Any(),"DPI 不应有滑块");
                var buttons=Children<Button>(devices).Where(v=>v.Content as string=="确认应用").ToArray();
                foreach(var d in r.Devices.Where(v=>v.Battery>=0))
                    Require(Children<TextBlock>(devices).Any(t=>t.Text.StartsWith(d.Battery+"%")),"电量显示错误");
                for(int j=0;j<entries.Length;j++){
                    var dpi=mice[j].Dpi;
                    var field=entries[j]; var button=buttons[j];
                    Require(field.Text==dpi.Current.ToString() && !button.IsEnabled,"当前读数不一致");
                    if(dpi.Values.Length<2) continue;
                    field.Text="0";
                    Require(!button.IsEnabled,"无效自定义 DPI 可提交");
                    for(int k=0;k<dpi.Values.Length;k++) {
                        Require(dpi.Advance(dpi.Values[k],1)==dpi.Values[Math.Min(k+1,dpi.Values.Length-1)] &&
                            dpi.Advance(dpi.Values[k],-1)==dpi.Values[Math.Max(k-1,0)],"硬件步进不符");
                    }
                    int next=dpi.Values.First(x=>x!=dpi.Current);
                    field.Text=next.ToString();
                    Require(button.IsEnabled,"合法输入无法应用");
                    field.Text=dpi.Current.ToString();
                    Require(!button.IsEnabled,"输入原值应禁用应用");
                    editors++;
                }
                var mouse=mice.FirstOrDefault(v=>v.Board!=null);
                if(mouse!=null) CheckEditor(ui,detected,i,mouse,render);
                if(r.CanAdd){
                    ui.PreviewPair();
                    Require(((Border)ui.Window.FindName("PairArea")).Visibility==Visibility.Visible && !ports.IsEnabled,"配对准备界面状态错误");
                    if(render && i==0) Snapshot(body,"pairing-instructions",740);
                    ui.CancelPair();
                    Require(ports.IsEnabled && ((Border)ui.Window.FindName("PairArea")).Visibility==Visibility.Collapsed,"取消准备界面失败");
                }
            }
            Console.WriteLine($"Surface: receivers={ports.Items.Count}, DPI editors={editors}, no device changes");
            app.Shutdown();
        }
    }
}
