using System;
using System.IO;
using System.Linq;

namespace LogiOffline
{
    internal static class OnboardChecks
    {
        // 全部基于本次从真实鼠标读出的扇区在内存验证，不发送保存命令。
        public static void ReadOnly(WirelessDevice mouse) {
            var dpi=mouse.Dpi;
            var board=mouse.Board;
            if(board==null){
                Console.WriteLine(mouse.Detail ?? "No readable onboard profile.");
                if(mouse.Model==0x4093) throw new InvalidOperationException("PRO X 板载资料没有读全。");
                return;
            }
            Console.WriteLine($"  board mode={board.Mode} active={board.Active} enabled={board.Profiles.Count}");
            foreach(var p in board.Profiles) {
                var levels=p.Levels;
                Console.WriteLine($"  P{p.Number} sector={p.Sector} bytes={p.Original.Length} default={p.DefaultIndex+1} levels={string.Join(",",levels)}");
                if(!p.Encode(levels,p.DefaultIndex,dpi).SequenceEqual(p.Original)) throw new Exception("读写编码不对称");
                for(int stage=0;stage<levels.Length;stage++){
                    var trial=p.Levels;
                    trial[stage]=dpi.Values.First(x=>!levels.Contains(x));
                    var updated=p.Encode(trial,stage,dpi);
                    OnboardProfile.Check(updated);
                    for(int i=0;i<p.Original.Length-2;i++)
                        if(i!=1 && i!=3+2*stage && i!=4+2*stage && p.Original[i]!=updated[i])
                            throw new Exception($"非目标字段变化 {i}");
                    var decoded=new OnboardProfile(p.Number,p.Sector,updated);
                    if(decoded.DefaultIndex!=stage || !decoded.Levels.SequenceEqual(trial) ||
                       !decoded.Encode(levels,p.DefaultIndex,dpi).SequenceEqual(p.Original))
                        throw new Exception("原始配置未能完整复原");
                    updated[3]^=1;
                    bool rejected=false;
                    try { OnboardProfile.Check(updated); } catch(InvalidDataException) { rejected=true; }
                    if(!rejected) throw new Exception("损坏的 DPI 数据通过了校验");
                }
                var illegal=p.Levels;
                illegal[0]=0;
                if(!Rejected(()=>p.Encode(illegal,p.DefaultIndex,dpi)) || !Rejected(()=>p.Encode(p.Levels,levels.Length,dpi)))
                    throw new Exception("未拒绝非法档位");
            }
        }
        static bool Rejected(Func<byte[]> operation){
            try {operation();return false;}
            catch(ArgumentException){return true;}
        }
    }
}
