using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;

namespace LogiOffline
{
    internal sealed class WirelessDevice
    {
        public int Slot, Model, Kind;
        public string Identity, Name;
        public bool Online, Charging;
        public int Battery=-1;
        public string Detail;
        public DpiOptions Dpi;
        public Onboard Board;
        public bool Mouse => Kind==2 || Kind==8;
        public string Category => Kind==1 ? "键盘" : Kind==2 ? "鼠标" : Kind==8 ? "轨迹球" : Kind==3 ? "数字键盘" : "外设";
        public string Code => Model.ToString("X4");
    }

    internal sealed class Receiver
    {
        public ReceiverPort Port;
        public int Capacity, Count, PairingsLeft;
        public string Identity, Trouble;
        public readonly List<WirelessDevice> Devices=new List<WirelessDevice>();
        public bool Complete=> Trouble==null && Devices.Count==Count;
        public bool CanAdd=>Complete && Count<Capacity && PairingsLeft!=0;
        public string Summary => !Complete ? "请重新检测" : Count+" / "+Capacity+" 已配对";
    }

    internal sealed class DpiOptions
    {
        public int Feature, Current;
        public int[] Values;
        public int Step {
            get {
                if(Values.Length<2) return 0;
                int step=Values[1]-Values[0];
                for(int i=2;i<Values.Length;i++) if(Values[i]-Values[i-1]!=step) return 0;
                return step;
            }
        }
        internal int Advance(int value,int delta) {
            int index=Array.BinarySearch(Values,value);
            int target=index>=0 ? index+delta : ~index+(delta<0?-1:0);
            return Values[Math.Max(0,Math.Min(Values.Length-1,target))];
        }
        static int Word(byte[] b,int offset) {
            if(offset+1>=b.Length) throw new InvalidDataException("鼠标返回的 DPI 数据不完整。");
            return (b[offset]<<8)|b[offset+1];
        }
        public static int ReadCurrent(Protocol io,int slot,int feature) {
            var v=io.Feature(slot,feature,2,0);
            if(v[0]!=0) throw new InvalidDataException("传感器编号不匹配。");
            int current=Word(v,1);
            return current==0 ? Word(v,3) : current;
        }
        public static DpiOptions Query(Protocol io,int slot) {
            int f=io.Find(slot,0x2201);
            if(f==0) return null;
            var raw=io.Feature(slot,f,1,0);
            if(raw[0]!=0 || raw.Length<5) throw new InvalidDataException("无法读取传感器档位。");
            // 设备可能返回离散档，也可能把区间编码为起点、步长标记和终点。
            var values=new SortedSet<int>();
            int previous=0;
            for(int i=1;i+1<raw.Length;i+=2){
                int v=Word(raw,i);
                if(v==0) break;
                if((v&0xE000)==0xE000){
                    int step=v & 0x1FFF, end=Word(raw,i+2);
                    if(previous==0 || step==0 || end<=previous || (end-previous)%step!=0)
                        throw new InvalidDataException("设备返回了无法确认的 DPI 步长。");
                    for(int n=previous+step;n<=end;n+=step) values.Add(n);
                    previous=end;
                    i+=2;
                } else {
                    values.Add(v);
                    previous=v;
                }
            }
            if(values.Count==0) throw new InvalidDataException("没有可用的 DPI 档位。");
            return new DpiOptions{ Feature=f, Values=values.ToArray(), Current=ReadCurrent(io,slot,f) };
        }
    }

    internal static class Devices
    {
        static string Token(byte[] data,int start,int count) => BitConverter.ToString(data,start,count);
        static string Text(byte[] data,int start,int length) {
            string name=Encoding.UTF8.GetString(data,start,Math.Min(length,data.Length-start));
            return new string(name.Where(c=>!char.IsControl(c) && c!='\uFFFD').ToArray()).Trim();
        }
        static WirelessDevice ReadSlot(Protocol io,int n,bool light) {
            byte[] data;
            try {data=io.Info(0x1F+n);}
            catch(DeviceError e) when(e.Legacy && (e.Code==3 || e.Code==8 || (e.Code==9 && light))) {
                // C547 对空的第二槽返回 09，还要用总数交叉检查，不能据此判断设备离线。
                return null;
            }
            if(data.Length<8) throw new InvalidDataException("配对信息不完整。");
            int id=data[3]*256+data[4];
            if(id==0 || id==65535) return null;
            var device=new WirelessDevice{ Slot=n,Model=id,Kind=data[7]&15 };
            device.Name=device.Category+" "+device.Code;
            try {
                var label=io.Info(0x3F+n);
                var name=Text(label,2,label[1]);
                if(name.Length>0) device.Name=name;
            } catch(DeviceError e) when(e.Legacy && (e.Code==2 || e.Code==3 || e.Code==9)) {
                device.Name=device.Category+" "+device.Code;
            }
            var extra=io.Info(0x2F+n);
            if(extra.Length<5) throw new InvalidDataException("缺少设备配对标识。");
            device.Identity=n+"-"+device.Code+"-"+Token(extra,1,4);
            return device;
        }
        internal static Receiver Table(Protocol io,ReceiverPort port) {
            var info=io.Info(3);
            var link=io.Connections();
            if(info.Length<7 || info[6]<1 || info[6]>6) throw new InvalidDataException("接收器没有返回有效的槽位数。");
            var r=new Receiver {Port=port,Identity=port.Key+"-"+Token(info,1,4),Capacity=info[6],
                                Count=link[1],PairingsLeft=link[2]>=5 ? link[2]-5 : -1};
            for(int n=1;n<=r.Capacity;n++) {
                var d=ReadSlot(io,n,!port.Unified);
                if(d!=null) r.Devices.Add(d);
            }
            if(r.Devices.Count!=r.Count) r.Trouble="接收器报告的已配对数与读取结果不一致，请刷新。";
            return r;
        }
        static void ReadBattery(Protocol io,WirelessDevice d) {
            // 设备只报告粗略等级时不伪造百分比。电量接口失败也不阻断 DPI 读取。
            int f=io.Find(d.Slot,0x1004);
            int command=f==0?0:1;
            if(f==0) f=io.Find(d.Slot,0x1000);
            if(f==0) return;
            var report=io.Feature(d.Slot,f,command);
            if(report[0]>0 && report[0]<=100 && report[2]<5) d.Battery=report[0];
            d.Charging=report[2]==1 || report[2]==2 || report[2]==4;
        }
        static void Inspect(Protocol io, WirelessDevice d) {
            byte[] rev;
            try { rev=io.Ping(d.Slot); }
            catch(DeviceError e) when(e.Legacy && e.Code==1) {
                d.Online=true;
                d.Detail="此设备使用 HID++ 1.0，无法读取可调 DPI。";
                return;
            }
            catch(DeviceError e) when(e.Legacy && (e.Code==4 || e.Code==8 || e.Code==9)) {
                d.Detail="已配对，未响应。唤醒设备后刷新。";
                return;
            }
            catch(TimeoutException) { d.Detail="设备未响应，请唤醒后刷新。"; return; }
            d.Online=true;
            if(d.Mouse) {
                d.Dpi=DpiOptions.Query(io,d.Slot);
                if(d.Dpi==null) d.Detail="设备未提供可调 DPI 接口 (2201)。";
                else {
                    try { d.Board=Onboard.Read(io,d.Slot,d.Dpi); }
                    catch(Exception e) when(e is IOException || e is InvalidDataException || e is TimeoutException) {
                        d.Detail="无法确认板载配置，已禁用板载写入。"+e.Message;
                    }
                }
            }
            if(rev[0]<2) return;
            try { ReadBattery(io,d); }
            catch(Exception ex) when(ex is DeviceError || ex is TimeoutException) {
                d.Battery=-1;
                System.Diagnostics.Debug.WriteLine("电量读取不可用："+ex.Message);
            }
            int nameId=io.Find(d.Slot,0x0005);
            if(nameId==0) return;
            int length=io.Feature(d.Slot,nameId,0)[0];
            if(length==0 || length>96) return;
            var bytes=new List<byte>();
            while(bytes.Count<length)
                bytes.AddRange(io.Feature(d.Slot,nameId,1,(byte)bytes.Count));
            var title=Text(bytes.ToArray(),0,length);
            if(title.Length>0) d.Name=title;
        }
        public static Receiver Read(ReceiverPort port) {
            try {
                using(var io=new Protocol(port)) {
                    var r=Table(io,port);
                    foreach(var d in r.Devices){
                        try { Inspect(io,d); }
                        catch(Exception e) when(e is IOException || e is TimeoutException || e is InvalidDataException){
                            d.Detail=e.Message;
                        }
                    }
                    return r;
                }
            }
            catch(Exception e) when(e is IOException || e is TimeoutException || e is InvalidDataException) {
                return new Receiver{Port=port,Trouble=e.Message};
            }
        }
        public static Receiver[] Scan() => HidDevices.Enumerate().AsParallel().AsOrdered().Select(Read).ToArray();

        // 操作前复查物理接收器与配对表，避免插拔或同型号设备换槽后操作旧对象。
        internal static Receiver Recheck(Protocol io,Receiver expected){
            var r=Table(io,expected.Port);
            if(!expected.Complete || !r.Complete || r.Identity!=expected.Identity ||
                !r.Devices.Select(d=>d.Identity).SequenceEqual(expected.Devices.Select(d=>d.Identity)))
                throw new IOException("接收器或配对关系已变化，请刷新后重新选择。");
            return r;
        }
        internal static int SetDpi(Receiver r,WirelessDevice d,int target,out int previous) {
            if(!r.Devices.Contains(d) || !d.Mouse || d.Dpi==null || Array.IndexOf(d.Dpi.Values,target)<0)
                throw new ArgumentOutOfRangeException(nameof(target),"请选择设备支持的 DPI。");
            using(var io=new Protocol(r.Port)) {
                Recheck(io,r);
                return SetSensor(io,d.Slot,target,out previous);
            }
        }
        internal static int SetSensor(Protocol io,int slot,int target,out int previous) {
            var fresh=DpiOptions.Query(io,slot);
            if(fresh==null || Array.IndexOf(fresh.Values,target)<0)
                throw new IOException("鼠标不再支持这个 DPI，请刷新。");
            if(fresh.Current==target) return previous=target;
            if(Array.IndexOf(fresh.Values,fresh.Current)<0)
                throw new IOException("无法确认可还原的 DPI，已取消本次调整。");
            // 在发送调速命令前记下实际读数，回读失败时仍可尝试恢复。
            previous=fresh.Current;
            io.Feature(slot,fresh.Feature,3,0,(byte)(target>>8),(byte)target);
            Thread.Sleep(130);
            int actual=DpiOptions.ReadCurrent(io,slot,fresh.Feature);
            if(actual!=target) throw new IOException("回读为 "+actual+" DPI。请检查 G HUB 或板载配置，再重新应用。");
            return actual;
        }
    }
}
