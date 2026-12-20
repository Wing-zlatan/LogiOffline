using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Automation;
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
            var quick=Children<Button>(devices).Where(b=>AutomationProperties.GetName(b).StartsWith("临时切换")).Take(5);
            Require(quick.Select(b=>int.Parse(b.Content.ToString())).SequenceEqual(profile.Levels),"快捷档位与硬件不符");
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
                var entries=Children<TextBox>(devices).Where(t=>AutomationProperties.GetName(t)=="输入鼠标 DPI").ToArray();
                var mice=r.Devices.Where(v=>v.Dpi!=null).ToArray();
                Require(entries.Length==mice.Length,"临时 DPI 输入框数量不一致");
                var sliders=Children<Slider>(devices).ToArray();
                var buttons=Children<Button>(devices).Where(v=>v.Content as string=="应用").ToArray();
                foreach(var d in r.Devices.Where(v=>v.Battery>=0))
                    Require(Children<TextBlock>(devices).Any(t=>t.Text.StartsWith(d.Battery+"%")),"电量显示错误");
                for(int j=0;j<entries.Length;j++){
                    var dpi=mice[j].Dpi;
                    var field=entries[j]; var slider=sliders[j];var button=buttons[j];
                    Require(field.Text==dpi.Current.ToString() && !button.IsEnabled,"当前读数不一致");
                    if(dpi.Values.Length<2) continue;
                    field.Text="0";
                    Require(!button.IsEnabled,"无效临时 DPI 可提交");
                    for(int k=0;k<dpi.Values.Length;k++) {
                        Require(dpi.Advance(dpi.Values[k],1)==dpi.Values[Math.Min(k+1,dpi.Values.Length-1)] &&
                            dpi.Advance(dpi.Values[k],-1)==dpi.Values[Math.Max(k-1,0)],"硬件步进不符");
                    }
                    int next=dpi.Values.First(x=>x!=dpi.Current);
                    field.Text=next.ToString();
                    Require(button.IsEnabled && dpi.Values[(int)slider.Value]==next,"档位未联动");
                    slider.Value=Array.IndexOf(dpi.Values,dpi.Current);
                    Require(field.Text==dpi.Current.ToString() && !button.IsEnabled,"滑块回到原值错误");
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
