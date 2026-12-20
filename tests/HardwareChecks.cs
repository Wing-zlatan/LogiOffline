using System;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace LogiOffline
{
    internal static class HardwareChecks
    {
        [STAThread]
        public static int Main(string[] args) {
            Console.OutputEncoding=Encoding.UTF8;
            try {
                var clock=Stopwatch.StartNew();
                var receivers=Devices.Scan();
                if(receivers.Length==0) throw new InvalidOperationException("没有连接接收器。");
                foreach(var r in receivers) {
                    Console.WriteLine($"{r.Port.Code} {r.Port.Family} {r.Count}/{r.Capacity} {r.Trouble}");
                    foreach(var d in r.Devices) {
                        Console.WriteLine($"  {d.Slot} {d.Code} {d.Name} online={d.Online} {d.Detail}");
                        var dpi=d.Dpi;
                        if(dpi==null) continue;
                        Console.WriteLine($"  DPI={dpi.Current}, min={dpi.Values.First()}, max={dpi.Values.Last()}, step={dpi.Step}, count={dpi.Values.Length}");
                        OnboardChecks.ReadOnly(d);
                        if(!dpi.Values.Contains(dpi.Current)) throw new InvalidOperationException("DPI 不在设备给出的档位内。");
                    }
                    if(!r.Complete) throw new InvalidOperationException("接收器读取不完整。");
                    using(var io=new Protocol(r.Port)) Devices.Recheck(io,r);
                }
                Console.WriteLine($"scan+check {clock.ElapsedMilliseconds} ms");
                SurfaceChecks.Run(receivers,args.Contains("--render"));
                return 0;
            } catch(Exception e) { Console.Error.WriteLine(e); return 1; }
        }
    }
}
