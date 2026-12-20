using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Windows.Interop;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

[assembly:AssemblyTitle("LogiOffline")]
[assembly:AssemblyProduct("LogiOffline")]
[assembly:AssemblyVersion("0.3.1.0")]
[assembly:AssemblyFileVersion("0.3.1.0")]

namespace LogiOffline
{
    internal static class Program
    {
        [STAThread]
        public static void Main() {
            using(var instance=new Mutex(true,@"Local\LogiOffline.Main",out bool first)){
                if(!first){MessageBox.Show("外设管理已打开，请切换到原窗口。","LogiOffline");return;}
                var app=new Application();
                try {
                    var panel=new PanelView();
                    app.Run(panel.Window);
                } catch(Exception e){
                    MessageBox.Show(e.GetBaseException().Message,"LogiOffline 启动失败",MessageBoxButton.OK,MessageBoxImage.Error);
                }
            }
        }
    }

    internal sealed partial class PanelView
    {
        public readonly Window Window;
        readonly ListBox ports;
        readonly StackPanel list;
        readonly TextBlock status, pairText;
        readonly DispatcherTimer devicesChanged=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(600) };
        readonly Button refresh,add,begin,cancel;
        readonly Border pairArea;
        readonly ScrollViewer scroller;
        Receiver[] receivers=Array.Empty<Receiver>();
        CancellationTokenSource pairing;
        bool busy,closeWhenDone;
        Receiver Selected => ports.SelectedIndex>=0 && ports.SelectedIndex<receivers.Length ? receivers[ports.SelectedIndex] : null;
        T Get<T>(string name) where T:class => (T)Window.FindName(name);
        Brush Color(string name) => (Brush)Window.FindResource(name);
        static readonly Brush ErrorColor=new SolidColorBrush(System.Windows.Media.Color.FromRgb(159,49,39));
        static readonly Brush Connected=new SolidColorBrush(System.Windows.Media.Color.FromRgb(38,87,177));
        static readonly Brush Muted=new SolidColorBrush(System.Windows.Media.Color.FromRgb(78,96,122));
        public PanelView() {
            using(var stream=Assembly.GetExecutingAssembly().GetManifestResourceStream("Main.xaml.gz"))
            using(var unzip=new GZipStream(stream,CompressionMode.Decompress))
                Window=(Window)XamlReader.Load(unzip);
            Window.MaxHeight=Math.Max(Window.MinHeight,Math.Min(Window.MaxHeight,SystemParameters.WorkArea.Height-30));
            Window.SourceInitialized+=(s,e)=>((HwndSource)PresentationSource.FromVisual(Window)).AddHook(DeviceMessage);
            Window.Closed+=(s,e)=>devicesChanged.Stop();
            devicesChanged.Tick+=async (s,e)=>{
                if(busy || !Window.IsEnabled) return;
                devicesChanged.Stop();
                try {
                    var actual=await Task.Run(HidDevices.Enumerate);
                    if(!Window.IsVisible) return;
                    if(busy || !Window.IsEnabled) { devicesChanged.Start(); return; }
                    if(!actual.Select(p=>p.Key+p.ShortPath+p.LongPath).SequenceEqual(
                            receivers.Select(r=>r.Port.Key+r.Port.ShortPath+r.Port.LongPath)))
                        await RefreshAsync();
                } catch(Exception ex){ ShowStatus("插拔检测失败。"+ex.GetBaseException().Message,true); }
            };
            ports=Get<ListBox>("Ports");
            list=Get<StackPanel>("Devices");
            status=Get<TextBlock>("Status");
            pairText=Get<TextBlock>("PairText");
            refresh=Get<Button>("Refresh"); add=Get<Button>("Add");
            begin=Get<Button>("Begin"); cancel=Get<Button>("Cancel");
            pairArea=Get<Border>("PairArea"); scroller=Get<ScrollViewer>("Scroller");
            Window.Loaded+=async (s,e)=>await RefreshAsync();
            Window.Closing+=(s,e)=>{
                if(!busy) {
                    if(HasEdits && MessageBox.Show(Window,"还有未写入的板载档位。放弃修改并退出？","未保存的修改",
                        MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No)!=MessageBoxResult.Yes) {
                        e.Cancel=true;
                        closeWhenDone=false;
                    }
                    return;
                }
                e.Cancel=true;
                closeWhenDone=true;
                if(pairing!=null) CancelPair();
            };
            ports.SelectionChanged+=(s,e)=>{ if(!busy) Render(); };
            refresh.Click+=async (s,e)=>await RefreshAsync();
            add.Click+=(s,e)=>PreviewPair();
            begin.Click+=async (s,e)=>await BeginPairAsync();
            cancel.Click+=(s,e)=>CancelPair();
            Window.PreviewKeyDown+=async(s,e)=>{
                if(e.Key==Key.Escape && pairArea.IsVisible) { e.Handled=true; CancelPair(); }
                if(e.Key==Key.F5 && !busy && !pairArea.IsVisible) {e.Handled=true;await RefreshAsync();}
            };
        }
        IntPtr DeviceMessage(IntPtr hwnd,int msg,IntPtr wp,IntPtr lp,ref bool handled) {
            // 只合并 USB 插拔引起的短时连续通知，不轮询设备，也不常驻后台。
            if(msg==0x219 && (wp.ToInt64()==7 || wp.ToInt64()==0x8000 || wp.ToInt64()==0x8004)) {
                devicesChanged.Stop();
                devicesChanged.Start();
            }
            return IntPtr.Zero;
        }
        void ShowStatus(string message,bool error=false){
            Get<Border>("Feedback").Visibility=string.IsNullOrEmpty(message)?Visibility.Collapsed:Visibility.Visible;
            status.Text=message;
            status.Foreground=error ? ErrorColor : Color("Soft");
        }
        void SetBusy(bool running) {
            busy=running;
            refresh.IsEnabled=ports.IsEnabled=list.IsEnabled=!running;
            add.IsEnabled=!running && Selected!=null && Selected.CanAdd;
            begin.IsEnabled=!running;
            if(!running && closeWhenDone) Window.Dispatcher.BeginInvoke(new Action(Window.Close));
        }
        public void Display(Receiver[] source,string key=null) {
            SetBusy(true);
            receivers=source;
            ports.ItemsSource=source.Select(r=>new {
                Family=r.Port.Unified ? "Unifying 优联" : r.Port.Family,
                Summary=r.Port.Code+(source.Count(p=>p.Port.Pid==r.Port.Pid)>1 ? " / "+r.Port.Tag:"")+"  ·  "+r.Summary
            }).ToArray();
            ports.SelectedIndex=source.Length==0 ? -1 : Math.Max(0,Array.FindIndex(source,r=>r.Port.Key==key));
            Render();
            SetBusy(false);
        }
        async Task RefreshAsync(string message=null,bool error=false) {
            if(busy) return;
            string last=Selected?.Port.Key;
            SetBusy(true);
            HidePair();
            ShowStatus("正在读取接收器和设备…");
            try {
                var actual=await Task.Run(Devices.Scan);
                Display(actual,last);
                if(message!=null) ShowStatus(message,error);
            } catch(Exception e) {
                Display(Array.Empty<Receiver>());
                ShowStatus((message==null?"":message+"  ")+"检测失败，"+e.GetBaseException().Message,true);
            }
        }
        void HidePair(){
            pairArea.Visibility=Visibility.Collapsed;
            add.Visibility=Visibility.Visible;
            begin.Visibility=Visibility.Visible;
            cancel.IsEnabled=true;
            ports.IsEnabled=list.IsEnabled=refresh.IsEnabled=!busy;
        }
        internal void PreviewPair(){
            var r=Selected;
            if(busy || r==null || !r.CanAdd) return;
            add.Visibility=Visibility.Collapsed;
            ports.IsEnabled=list.IsEnabled=refresh.IsEnabled=false;
            pairArea.Visibility=Visibility.Visible;
            pairText.Text=r.Port.Code+"  ·  "+(r.Port.Unified
              ? "请选带橙色优联标志的设备。"
              : "请确认 LIGHTSPEED 设备型号与接收器匹配，优联和 Bolt 不通用。")+
                "点击开始后，将设备靠近接收器，重新打开电源或长按配对键。";
            ShowStatus("配对窗口将开放 30 秒。请确保附近只有目标设备在尝试配对。");
        }
        internal void CancelPair() {
            if(pairing!=null){
                pairing.Cancel();
                cancel.IsEnabled=false;
                pairText.Text="正在关闭配对窗口…";
            } else if(!busy) Render();
        }
        async Task BeginPairAsync(){
            var r=Selected;
            if(busy || r==null || !r.CanAdd) return;
            SetBusy(true);
            begin.Visibility=Visibility.Collapsed;
            pairText.Text="正在核对接收器…";
            ShowStatus("正在配对 "+r.Port.Family+"  ·  "+r.Port.Code);
            pairing=new CancellationTokenSource();
            string result;
            bool failed=false;
            try {
                var source=pairing;
                result=await Task.Run(()=>Pairing.Run(r,source.Token,left=>Window.Dispatcher.Invoke(()=>{
                    if(!source.IsCancellationRequested) pairText.Text="正在等待新设备    "+left+" 秒\n请重新打开外设电源，或长按配对键。";
                })));
            } catch(Exception e){ result=e.Message; failed=true; }
            finally {
                pairing.Dispose(); pairing=null;
                HidePair(); SetBusy(false);
            }
            if(!closeWhenDone) await RefreshAsync(result,failed);
        }
        async Task RemoveAsync(Receiver r,WirelessDevice d) {
            if(busy || !r.Complete || r!=Selected) return;
            if(HasDraft(r,d)){ ShowStatus("请先写入或取消编辑，再解除配对。",true);return; }
            var text="将 "+d.Name+"（槽位 "+d.Slot+"）从 "+r.Port.Family+" "+r.Port.Code+" 解除配对？\n\n"+
                "此设备会立即失去当前无线连接。请先准备备用鼠标或键盘，重新连接时需要再次配对。";
            if(!r.Port.Unified) text+="\n部分 LIGHTSPEED 型号可能需要原厂工具才能重新配对。";
            if(MessageBox.Show(Window,text,"解除配对",MessageBoxButton.YesNo,MessageBoxImage.Warning,MessageBoxResult.No)!=MessageBoxResult.Yes) return;
            await ChangeAsync("正在解除配对…",()=>Pairing.Remove(r,d));
        }
        async Task ChangeAsync(string progress,Func<string> edit,Action verified=null){
            if(busy) return;
            SetBusy(true);
            ShowStatus(progress);
            string result;
            bool failed=false;
            try { result=await Task.Run(edit); verified?.Invoke(); }
            catch(Exception e) { result=e.Message; failed=true; }
            finally { SetBusy(false); }
            if(!closeWhenDone) await RefreshAsync(result,failed);
        }
        void Render() {
            HidePair();
            list.Children.Clear();
            scroller.ScrollToTop();
            var r=Selected;
            add.IsEnabled=!busy && r!=null && r.CanAdd;
            if(r==null){
                list.Children.Add(Label("未检测到支持的 USB 接收器。",18,Color("Ink")));
                ShowStatus("插入 Unifying 或 LIGHTSPEED 接收器后，点击刷新设备。");
                return;
            }
            if(r.Devices.Count==0 && r.Complete)
                list.Children.Add(Label("此接收器尚未配对外设。",17,Color("Ink")));
            foreach(var d in r.Devices) RenderDevice(r,d);
            if(!r.Complete){ShowStatus(r.Trouble ?? "未读全配对表，请刷新。",true);return;}
            if(r.PairingsLeft==0){ShowStatus("接收器的剩余配对次数为零。",true);return;}
            if(r.Devices.Any(d=>!d.Online)){ShowStatus(r.CanAdd?"唤醒设备后按 F5 刷新，已有配对仍保留。":"接收器已满，未响应的设备仍占用配对位置。");return;}
            if(!r.CanAdd){ShowStatus("接收器已满。需要添加设备时，请先解除不再使用的绑定。");return;}
            ShowStatus(r.PairingsLeft>0?"接收器剩余配对次数 "+r.PairingsLeft+"。":"");
        }
        static TextBlock Label(string text,double size,Brush color,bool emphasis=false) =>
            new TextBlock { Text=text,FontSize=size,Foreground=color,FontWeight=emphasis?FontWeights.SemiBold:FontWeights.Normal,
                TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center };
        static void Place(Grid host,FrameworkElement e,int col) { Grid.SetColumn(e,col); host.Children.Add(e); }
        static Grid Columns(params double[] widths) {
            var grid=new Grid();
            foreach(double w in widths)
                grid.ColumnDefinitions.Add(new ColumnDefinition{Width=w<0?new GridLength(1,GridUnitType.Star):w==0?GridLength.Auto:new GridLength(w)});
            return grid;
        }
        Button ButtonOf(string label,string style) => new Button{Content=label,Style=(Style)Window.FindResource(style)};
        void RenderDevice(Receiver r,WirelessDevice d) {
            var section=new StackPanel();
            list.Children.Add(new Border {BorderBrush=Color("Rule"),BorderThickness=new Thickness(0,1,0,0),
                Padding=new Thickness(0,15,0,13),Child=section});
            var row=Columns(45,-1,0,0,0);
            section.Children.Add(row);
            var icon=new System.Windows.Shapes.Path { Data=(Geometry)Window.FindResource(d.Mouse?"Mouse":d.Kind==1?"Keyboard":"Dongle"),
                Stroke=Color("Accent"),StrokeThickness=1.55,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round };
            Place(row,new Viewbox{Width=d.Kind==1?40:28,Height=40,HorizontalAlignment=HorizontalAlignment.Left,Child=icon},0);
            var title=new StackPanel {Margin=new Thickness(0,0,10,0)};
            title.Children.Add(Label(d.Name,18,Color("Ink"),true));
            string mode=d.Board==null?d.Category:d.Board.Mode==1?"板载模式":"软件模式";
            var code=Label(mode+"  ·  槽位 "+d.Slot+"  ·  "+d.Code,13,Muted);
            code.Margin=new Thickness(0,3,0,0);
            title.Children.Add(code);
            Place(row,title,1);
            var state=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,12,0)};
            Brush ink=d.Online?Connected:Muted;
            state.Children.Add(new Ellipse{Width=8,Height=8,Fill=ink,Margin=new Thickness(0,0,7,0)});
            state.Children.Add(Label(d.Online?"在线":"未响应",14,ink));
            Place(row,state,2);
            if(d.Battery>=0) Place(row,BatteryMark(d),3);
            var remove=ButtonOf("解除配对","Remove");
            remove.VerticalAlignment=VerticalAlignment.Center;
            remove.IsEnabled=r.Complete && r.PairingsLeft!=0;
            remove.Click+=async(s,e)=>await RemoveAsync(r,d);
            Place(row,remove,4);
            if(d.Online && d.Detail!=null){
                var note=Label(d.Detail,14,Muted);
                note.Margin=new Thickness(0,14,0,0);
                section.Children.Add(note);
            }
            if(d.Dpi!=null && r.Complete) {
                if(d.Board!=null) RenderOnboard(section,r,d);
                else RenderDpi(section,r,d);
            }
        }

        FrameworkElement BatteryMark(WirelessDevice d) {
            Brush ink=d.Battery<=15 && !d.Charging?ErrorColor:Connected;
            var pack=new StackPanel{Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,11,0)};
            var cell=new Border{Width=22,Height=12,BorderThickness=new Thickness(1),BorderBrush=ink,CornerRadius=new CornerRadius(3),Padding=new Thickness(1),
                Child=new Border{HorizontalAlignment=HorizontalAlignment.Left,Width=Math.Round(18*d.Battery/100.0),Background=ink,CornerRadius=new CornerRadius(1)}};
            pack.Children.Add(cell);
            pack.Children.Add(new Rectangle{Width=2,Height=5,Fill=ink,Margin=new Thickness(1,0,5,0)});
            pack.Children.Add(Label(d.Battery+"%"+(d.Charging?" 充电中":""),14,Color("Ink"),true));
            return pack;
        }
        static void StepKeys(TextBox field,DpiOptions dpi) {
            field.PreviewKeyDown+=(s,e)=>{
                if(e.Key!=Key.Up && e.Key!=Key.Down) return;
                e.Handled=true;
                if(!int.TryParse(field.Text,NumberStyles.None,CultureInfo.InvariantCulture,out int v)) return;
                field.Text=dpi.Advance(v,e.Key==Key.Up?1:-1).ToString(CultureInfo.InvariantCulture);
                field.SelectAll();
            };
        }
        void RenderDpi(StackPanel group,Receiver r,WirelessDevice d) {
            var dpi=d.Dpi;
            var values=dpi.Values;
            var row=Columns(0,-1,94,0);
            row.Margin=new Thickness(0,15,0,0);
            group.Children.Add(row);
            var caption=Label("临时 DPI",15,Color("Ink"),true);
            Place(row,caption,0);
            var field=new TextBox{MaxLength=5,Text=dpi.Current.ToString(),FontSize=17,FontWeight=FontWeights.SemiBold,
                VerticalContentAlignment=VerticalAlignment.Center,TextAlignment=TextAlignment.Center,BorderThickness=new Thickness(0),Foreground=Color("Ink")};
            AutomationProperties.SetName(field,"输入鼠标 DPI");
            StepKeys(field,dpi);
            var box=new Border{Height=37,BorderBrush=Color("Rule"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(6),
                Padding=new Thickness(4,2,4,2),Background=Brushes.White,Child=field};
            Place(row,box,2);
            var apply=ButtonOf("应用","Action");
            apply.Padding=new Thickness(17,7,17,7);
            apply.Margin=new Thickness(10,0,0,0);
            apply.IsEnabled=false;
            Place(row,apply,3);
            var slide=new Slider{Minimum=0,Maximum=values.Length-1,TickFrequency=1,SmallChange=1,LargeChange=1,
                Value=Math.Max(0,Array.IndexOf(values,dpi.Current)),IsSnapToTickEnabled=true,IsMoveToPointEnabled=true,
                Margin=new Thickness(16,0,16,0),Style=(Style)Window.FindResource("Resolution")};
            AutomationProperties.SetName(slide,"选择 DPI 档位");
            slide.ToolTip=values.First()+"–"+values.Last()+" DPI"+(dpi.Step>0?"，步长 "+dpi.Step:"");
            Place(row,slide,1);
            var tip=Label("",14,ErrorColor);
            tip.Margin=new Thickness(0,6,0,0);
            tip.Visibility=Visibility.Collapsed;
            group.Children.Add(tip);
            bool updating=false;
            int requested=dpi.Current;
            field.GotKeyboardFocus+=(s,e)=>{ field.SelectAll(); box.BorderBrush=Color("Accent"); };
            field.LostKeyboardFocus+=(s,e)=>box.BorderBrush=Color("Rule");
            field.TextChanged+=(s,e)=>{
                int index=int.TryParse(field.Text,NumberStyles.None,CultureInfo.InvariantCulture,out requested)?Array.IndexOf(values,requested):-1;
                tip.Visibility=index<0?Visibility.Visible:Visibility.Collapsed;
                if(index<0) tip.Text="请选择有效档位，例如 "+values.OrderBy(v=>Math.Abs(v-requested)).First()+" DPI。";
                apply.IsEnabled=index>=0 && requested!=dpi.Current;
                if(index>=0){updating=true;slide.Value=index;updating=false;}
            };
            slide.ValueChanged+=(s,e)=>{
                if(!updating) field.Text=values[(int)Math.Round(slide.Value)].ToString();
            };
            Func<Task> commit=async ()=>{
                if(!apply.IsEnabled || r!=Selected || busy) return;
                int goal=requested;
                await ChangeAsync("正在设置临时 DPI…",()=>"当前 "+Devices.SetDpi(r,d,goal)+" DPI。");
            };
            apply.Click+=async(s,e)=>await commit();
            field.KeyDown+=async(s,e)=>{ if(e.Key==Key.Enter){e.Handled=true;await commit();} };
        }
    }
}
