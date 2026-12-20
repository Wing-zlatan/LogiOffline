using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace LogiOffline
{
    internal static class Pairing
    {
        public const byte Seconds=30;
        static string ErrorHint(int code) {
            switch(code){
                case 1: return "配对超时，请检查电源后重试。";
                case 2: return "接收器不支持此设备。";
                case 3: return "配对槽已满。";
                case 6: return "设备没有在规定时间内完成配对。";
                default:return "配对失败，设备错误码 "+code.ToString("X2")+"。";
            }
        }
        public static string Run(Receiver expected, CancellationToken cancel,Action<int> tick) {
            using(var io=new Protocol(expected.Port)) {
                var before=Devices.Recheck(io,expected);
                if(!before.CanAdd) throw new IOException("接收器没有可用配对位置或配对次数。");
                if(cancel.IsCancellationRequested) return "已取消配对。";
                bool closed=false,opened=false,attempted=false,change=false;
                int fault=0;
                io.Notification=r=>{
                    if(r[1]==255 && r[2]==0x4A){
                        closed=(r[3]&1)==0;
                        fault=r[4];
                    }
                    if(r[2]==0x41 && r[1]>=1 && r[1]<=before.Capacity) change=true;
                };
                try {
                    attempted=true;
                    io.OpenPairing(Seconds);
                    opened=true;
                    var clock=Stopwatch.StartNew();
                    int prior=-1;
                    long checkAt=850;
                    while(!closed && !cancel.IsCancellationRequested && clock.Elapsed.TotalSeconds<Seconds){
                        int timeLeft=Seconds-(int)clock.Elapsed.TotalSeconds;
                        if(prior!=timeLeft) { tick(timeLeft); prior=timeLeft; }
                        io.Listen(100);
                        // 其他软件可能关闭无线通知，定期读回计数，避免更改接收器全局通知开关。
                        if(!closed && !cancel.IsCancellationRequested && (change || clock.ElapsedMilliseconds>=checkAt)){
                            change=false;
                            try { if(io.Connections()[1]!=before.Count) break; }
                            catch(DeviceError e) when(e.Legacy && e.Code==7){ checkAt=clock.ElapsedMilliseconds+500; continue; }
                            checkAt=clock.ElapsedMilliseconds+1000;
                        }
                    }
                }
                catch(DeviceError e) when(!opened) {
                    attempted=false;
                    string reason=e.Code==5 ? "接收器没有可用配对槽。" :
                        e.Code==7 ? "接收器正忙，请结束其他配对操作再试。" : "固件未接受配对请求。请确认接收器和外设匹配。";
                    throw new IOException(reason+" "+e.Message,e);
                }
                finally {
                    if(attempted && !closed) {
                        try { io.ClosePairing(); }
                        catch(Exception e) when(e is IOException || e is TimeoutException) {
                            throw new IOException("无法确认配对窗口已关闭。请等待 30 秒后刷新核对。"+e.Message,e);
                        }
                    }
                }
                // 只有配对表中出现新的设备标识才报告成功。
                Thread.Sleep(240);
                var after=Devices.Table(io,expected.Port);
                if(!after.Complete || after.Identity!=before.Identity)
                    throw new IOException("无法确认配对结果，请刷新接收器。");
                var added=after.Devices.FirstOrDefault(d=>!before.Devices.Any(old=>old.Identity==d.Identity));
                if(before.Devices.Any(old=>!after.Devices.Any(d=>d.Identity==old.Identity)))
                    throw new IOException("检测到原有绑定发生变化，请核对接收器上的设备。");
                if(added!=null) return "配对成功，已在槽位 "+added.Slot+" 找到 "+added.Name+"。";
                if(cancel.IsCancellationRequested) return "已取消配对，原有绑定未变。";
                if(fault!=0) throw new IOException(ErrorHint(fault));
                return "未发现新绑定。请确认设备兼容、处于配对模式并靠近接收器。";
            }
        }
        public static string Remove(Receiver expected, WirelessDevice target) {
            if(!expected.Devices.Contains(target)) throw new IOException("请选择需要解除配对的设备。");
            using(var io=new Protocol(expected.Port)) {
                var before=Devices.Recheck(io,expected);
                if(before.PairingsLeft==0) throw new IOException("接收器没有剩余配对次数，不能安全地移除设备。");
                io.Unpair(target.Slot);
                Thread.Sleep(260);
                var after=Devices.Table(io,expected.Port);
                if(!after.Complete || after.Identity!=before.Identity ||
                    !before.Devices.Where(x=>x.Slot!=target.Slot).Select(x=>x.Identity).SequenceEqual(after.Devices.Select(x=>x.Identity)))
                    throw new IOException("无法确认解绑结果，请重新检测配对表。");
                return target.Name+" 已解除配对。";
            }
        }
    }
}
