using System;
using System.Diagnostics;
using System.IO;
using System.Threading;

namespace LogiOffline
{
    internal sealed class DeviceError : IOException
    {
        public readonly int Code;
        public readonly bool Legacy;
        public DeviceError(byte code, bool legacy) : base("设备返回 HID++ " + (legacy ? "1" : "2") + " 错误 " + code.ToString("X2") + "。") {
            Code=code; Legacy=legacy;
        }
    }

    internal sealed class Protocol : IDisposable
    {
        readonly HidPipe small,large;
        readonly WaitHandle[] wait;
        int id=Environment.TickCount & 7;
        public Action<byte[]> Notification;
        public Protocol(ReceiverPort port) {
            small=new HidPipe(port.ShortPath,7);
            try { large=new HidPipe(port.LongPath,20); }
            catch { small.Dispose(); throw; }
            wait=new[]{small.Ready,large.Ready};
        }
        public void Dispose(){ large.Dispose(); small.Dispose(); }
        byte[] Read(int timeout) {
            int i=WaitHandle.WaitAny(wait,timeout);
            if(i==WaitHandle.WaitTimeout) return null;
            return (i==0 ? small : large).Receive();
        }
        public void Listen(int timeout) {
            var r=Read(timeout);
            if(r!=null) Notification?.Invoke(r);
        }
        byte[] Exchange(int slot,int command,int address,byte[] values,int timeout,bool matchIndex,bool ping) {
            if(values.Length>16) throw new ArgumentOutOfRangeException(nameof(values));
            bool longFrame=values.Length>3 || command==0x82;
            byte[] packet=new byte[longFrame?20:7];
            packet[0]=(byte)(longFrame?0x11:0x10);
            packet[1]=(byte)slot; packet[2]=(byte)command; packet[3]=(byte)address;
            values.CopyTo(packet,4);
            // 共享管理接口，排空旧消息并用命令号、软件编号与子索引过滤并发响应。
            for(int i=0;i<64;i++){
                var old=Read(0);
                if(old==null) break;
                Notification?.Invoke(old);
            }
            (longFrame?large:small).Send(packet);
            var start=Stopwatch.StartNew();
            while(start.ElapsedMilliseconds<timeout) {
                var r=Read(Math.Max(0,timeout-(int)start.ElapsedMilliseconds));
                if(r==null) break;
                if(r[1]==slot) {
                    if((r[2]==0x8F || r[2]==0xFF) && r[3]==command && r[4]==address)
                        throw new DeviceError(r[5],r[2]==0x8F);
                    if(r[2]==command && r[3]==address && (!matchIndex || r[4]==values[0]) && (!ping || r[6]==values[2])) {
                        var data=new byte[r.Length-4];
                        Buffer.BlockCopy(r,4,data,0,data.Length);
                        return data;
                    }
                }
                Notification?.Invoke(r);
            }
            throw new TimeoutException("接收器未响应 " + command.ToString("X2") + "/" + address.ToString("X2") + "，请唤醒设备后刷新。");
        }
        public byte[] Info(int index) => Exchange(255,0x83,0xB5,new[]{(byte)index},650,true,false);
        public void OpenPairing(byte seconds) => Exchange(255,0x80,0xB2,new byte[]{1,0,seconds},1200,false,false);
        public void ClosePairing() => Exchange(255,0x80,0xB2,new byte[]{2,0,0},1200,false,false);
        public void Unpair(int slot) => Exchange(255,0x80,0xB2,new byte[]{3,checked((byte)slot),0},1400,false,false);
        public byte[] Connections() => Exchange(255,0x81,2,Array.Empty<byte>(),650,false,false);
        public byte[] Ping(int slot) => Exchange(slot,0,0x10 | Next(),new byte[]{0,0,(byte)Environment.TickCount},1800,false,true);
        int Next() => 8 | (++id & 7);
        public byte[] Feature(int slot,int index,int function,params byte[] data) =>
            Exchange(slot,index,(function<<4) | Next(),data,950,false,false);
        // 擦写闪存可能需要额外时间。超时后不重发，避免同一个数据块被提交两次。
        public byte[] MemoryRequest(int slot,int feature,int function,params byte[] data) =>
            Exchange(slot,feature,(function<<4) | Next(),data,3000,false,false);
        public int Find(int slot,int feature) => Feature(slot,0,0,(byte)(feature>>8),(byte)feature)[0];
    }
}
