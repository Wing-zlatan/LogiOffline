using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace LogiOffline
{
    internal sealed partial class PanelView
    {
        const int TrialSeconds=15;

        async Task<int> TryDpiAsync(Receiver r,WirelessDevice d,int value,int index) {
            int previous=0,previousIndex=-1;
            var profile=d.Board?.Selected;
            bool keep=false;
            try {
                int actual=await Task.Run(()=>index>=0
                    ? Onboard.Switch(r,d,profile,index,out previous,out previousIndex)
                    : Devices.SetDpi(r,d,value,out previous));
                if(actual==previous) return actual;
                if(!closeWhenDone) keep=await ConfirmDpiAsync(actual,previous);
                if(keep) return actual;
            } finally {
                // 超时、取消、关闭及写后回读异常都走同一条还原路径。再次核对接收器和设备身份。
                if(!keep && previous>0 && previous!=value) {
                    ShowStatus("正在还原 "+previous+" DPI…");
                    try {
                        await Task.Run(()=>{
                            // 手动设置过的灵敏度可能与原档号不同，先复原档号再核对传感器。
                            if(previousIndex>=0 && Onboard.Switch(r,d,profile,previousIndex,out _,out _)==previous) return;
                            Devices.SetDpi(r,d,previous,out _);
                        });
                    } catch(Exception ex) when(ex is IOException || ex is InvalidDataException || ex is TimeoutException ||
                                                ex is UnauthorizedAccessException || ex is ArgumentException) {
                        closeWhenDone=false;
                        throw new IOException("未能确认已还原到 "+previous+" DPI。请检查连接并刷新。"+ex.Message,ex);
                    }
                }
            }
            return previous;
        }

        internal async Task<bool> ConfirmDpiAsync(int actual,int previous) {
            var panel=Get<Border>("DpiTrial");
            var countdown=Get<TextBlock>("Countdown");
            Get<TextBlock>("TrialTitle").Text="保留 "+actual+" DPI 吗？";
            ShowStatus("");
            scroller.Visibility=Visibility.Collapsed;
            panel.Visibility=Visibility.Visible;
            var answer=dpiDecision=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var timer=new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(200) };
            var clock=Stopwatch.StartNew();
            void Tick() {
                int remaining=TrialSeconds-(int)clock.Elapsed.TotalSeconds;
                if(remaining<=0) answer.TrySetResult(false);
                else countdown.Text=remaining+" 秒后自动还原为 "+previous+" DPI";
            }
            timer.Tick+=(s,e)=>Tick();
            try {
                Tick();
                timer.Start();
                if(Window.IsActive) Get<Button>("KeepDpi").Focus();
                return await answer.Task && clock.Elapsed.TotalSeconds<TrialSeconds && !closeWhenDone;
            } finally {
                timer.Stop();
                dpiDecision=null;
                panel.Visibility=Visibility.Collapsed;
                scroller.Visibility=Visibility.Visible;
            }
        }
    }
}
