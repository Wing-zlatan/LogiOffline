using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace LogiOffline
{
    internal sealed class ReceiverPort
    {
        public Guid Container;
        public int Pid;
        public string ShortPath, LongPath;
        public bool Unified => Pid == 0xC52B || Pid == 0xC532;
        public string Family => Unified ? "Unifying" : "LIGHTSPEED";
        public string Code => Pid.ToString("X4");
        public string Key => Code + "-" + Container.ToString("N");
        public string Tag => Container.ToString("N").Substring(0, 4).ToUpperInvariant();
    }

    internal static class Native
    {
        [StructLayout(LayoutKind.Sequential)]
        internal struct InterfaceData { public int Size; public Guid Class; public uint Flags; public IntPtr Reserved; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct HardwareId { public int Size; public ushort Vid, Pid, Version; }
        [StructLayout(LayoutKind.Sequential)]
        internal struct Key { public Guid Format; public uint Property; }
        [StructLayout(LayoutKind.Sequential,Size=64)]
        internal struct Caps { public ushort Usage,Page,Input,Output,Feature; }

        [DllImport("hid.dll")] internal static extern void HidD_GetHidGuid(out Guid id);
        [DllImport("hid.dll", SetLastError=true)] internal static extern bool HidD_GetAttributes(SafeFileHandle h,ref HardwareId id);
        [DllImport("hid.dll", SetLastError=true)] internal static extern bool HidD_GetPreparsedData(SafeFileHandle h,out IntPtr info);
        [DllImport("hid.dll")] internal static extern bool HidD_FreePreparsedData(IntPtr info);
        [DllImport("hid.dll")] internal static extern int HidP_GetCaps(IntPtr info,out Caps caps);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern IntPtr SetupDiGetClassDevs(ref Guid id,string enumerator,IntPtr parent,int flags);
        [DllImport("setupapi.dll",SetLastError=true)] internal static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr device,ref Guid id,int index, ref InterfaceData info);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref InterfaceData info, IntPtr data,int size,out int required,ref InterfaceData dev);
        [DllImport("setupapi.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern bool SetupDiGetDeviceProperty(IntPtr set,ref InterfaceData dev,ref Key key,out uint type,out Guid value,int size,out int required,int flags);
        [DllImport("setupapi.dll")] internal static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)] internal static extern SafeFileHandle CreateFile(string path,uint access,int sharing,IntPtr security,int mode,uint flags,IntPtr template);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern bool ReadFile(SafeFileHandle h, IntPtr data, int count,IntPtr read,IntPtr ov);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern bool WriteFile(SafeFileHandle h, IntPtr data, int count,IntPtr written,IntPtr ov);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern bool GetOverlappedResult(SafeFileHandle h,IntPtr ov,out int count,bool wait);
        [DllImport("kernel32.dll",SetLastError=true)] internal static extern bool CancelIoEx(SafeFileHandle h,IntPtr ov);

        internal static Exception Error(string what, int code) =>
            new IOException(what + " (" + code + ") " + new Win32Exception(code).Message);
    }

    internal static class HidDevices
    {
        // 按已知协议限定 USB 型号，避免向其他厂商接口发送指令。
        static readonly int[] Products = { 0xC52B, 0xC532, 0xC547, 0xC539, 0xC53A, 0xC53D, 0xC53F, 0xC541, 0xC545, 0xC54D };
        public static List<ReceiverPort> Enumerate()
        {
            var found = new Dictionary<Guid,ReceiverPort>();
            Native.HidD_GetHidGuid(out var hid);
            IntPtr set=Native.SetupDiGetClassDevs(ref hid,null,IntPtr.Zero,0x12);
            if (set==new IntPtr(-1)) throw Native.Error("无法枚举 USB 接口",Marshal.GetLastWin32Error());
            var info=new Native.InterfaceData { Size=Marshal.SizeOf(typeof(Native.InterfaceData)) };
            var dev=info;
            IntPtr detail=Marshal.AllocHGlobal(4096);
            try {
                Marshal.WriteInt32(detail,IntPtr.Size==8 ? 8 : 6);
                for(int i=0; ; i++) {
                    if(!Native.SetupDiEnumDeviceInterfaces(set,IntPtr.Zero,ref hid,i,ref info)) {
                        int err=Marshal.GetLastWin32Error();
                        if(err==259) break;
                        throw Native.Error("枚举设备失败",err);
                    }
                    if(!Native.SetupDiGetDeviceInterfaceDetail(set,ref info,detail,4096,out int needed,ref dev)) continue;
                    string path=Marshal.PtrToStringUni(IntPtr.Add(detail,4));
                    if(path.IndexOf("vid_046d&pid_",StringComparison.OrdinalIgnoreCase)<0) continue;
                    using(var h=Native.CreateFile(path,0,3,IntPtr.Zero,3,0,IntPtr.Zero)) {
                        var id=new Native.HardwareId { Size=Marshal.SizeOf(typeof(Native.HardwareId)) };
                        if(h.IsInvalid || !Native.HidD_GetAttributes(h,ref id) || id.Vid!=0x046D || !Products.Contains(id.Pid)) continue;
                        if(!Native.HidD_GetPreparsedData(h,out var pp)) continue;
                        Native.Caps caps;
                        try { if(Native.HidP_GetCaps(pp,out caps)!=0x110000) continue; }
                        finally { Native.HidD_FreePreparsedData(pp); }
                        // 仅使用 HID++ 短/长报告，不打开系统键盘、鼠标和配对数据流。
                        if(caps.Page<0xFF00 || (caps.Input!=7 && caps.Input!=20) || caps.Input!=caps.Output) continue;
                        var key=new Native.Key {Format=new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),Property=2};
                        if(!Native.SetupDiGetDeviceProperty(set,ref dev,ref key,out uint type,out Guid guid,16,out needed,0) || guid==Guid.Empty)
                            throw Native.Error("读取接收器标识失败",Marshal.GetLastWin32Error());
                        if(!found.TryGetValue(guid,out var port))
                            found.Add(guid,port=new ReceiverPort{Container=guid,Pid=id.Pid});
                        if(port.Pid!=id.Pid) throw new IOException("接收器标识冲突，请重新插入。");
                        if(caps.Input==7) port.ShortPath=path;
                        else port.LongPath=path;
                    }
                }
            } finally {
                Marshal.FreeHGlobal(detail);
                Native.SetupDiDestroyDeviceInfoList(set);
            }
            return found.Values.OrderBy(p=>p.Unified).ThenBy(p=>p.Key).ToList();
        }
    }

    // 每个厂商通道只挂起一次异步读取。退出时先取消请求并等待完成，再释放非托管缓冲区。
    internal sealed class HidPipe : IDisposable
    {
        readonly SafeFileHandle file;
        readonly int length;
        sealed class Operation : IDisposable
        {
            public readonly ManualResetEvent Signal=new ManualResetEvent(false);
            public readonly IntPtr Block=Marshal.AllocHGlobal(32);
            public readonly IntPtr Buffer=Marshal.AllocHGlobal(20);
            public bool Pending;
            public void Reset() {
                Signal.Reset();
                for(int i=0;i<32;i+=4) Marshal.WriteInt32(Block,i,0);
                Marshal.WriteIntPtr(Block,2*IntPtr.Size+8,Signal.SafeWaitHandle.DangerousGetHandle());
            }
            public void Dispose(){ Signal.Dispose(); Marshal.FreeHGlobal(Buffer); Marshal.FreeHGlobal(Block); }
        }
        readonly Operation input,output;
        public WaitHandle Ready=>input.Signal;
        public HidPipe(string path,int len) {
            if(string.IsNullOrEmpty(path)) throw new IOException("接收器缺少 HID++ 管理接口。");
            length=len;
            file=Native.CreateFile(path,0xC0000000,3,IntPtr.Zero,3,0x40000000,IntPtr.Zero);
            if(file.IsInvalid) throw Native.Error("无法访问接收器，请检查连接或其他外设软件",Marshal.GetLastWin32Error());
            input=new Operation(); output=new Operation();
            try { Listen(); } catch { Dispose(); throw; }
        }
        void Begin(Operation op,bool write) {
            op.Reset();
            bool ok=write ? Native.WriteFile(file,op.Buffer,length,IntPtr.Zero,op.Block)
                          : Native.ReadFile(file,op.Buffer,length,IntPtr.Zero,op.Block);
            int err=ok ? 0 : Marshal.GetLastWin32Error();
            if(!ok && err!=997) throw Native.Error("接收器通信失败",err);
            op.Pending=true;
            if(ok) op.Signal.Set();
        }
        void Finish(Operation op) {
            bool ok=Native.GetOverlappedResult(file,op.Block,out int size,true);
            op.Pending=false;
            if(!ok) throw Native.Error("USB 设备已断开或通信失败",Marshal.GetLastWin32Error());
            if(size!=length) throw new IOException("HID++ 报告长度异常。");
        }
        void Listen(){ Begin(input,false); }
        public byte[] Receive(){
            Finish(input);
            var report=new byte[length];
            Marshal.Copy(input.Buffer,report,0,length);
            Listen();
            return report;
        }
        public void Send(byte[] report){
            if(report.Length!=length) throw new ArgumentException("报告长度错误");
            Marshal.Copy(report,0,output.Buffer,length);
            Begin(output,true);
            if(!output.Signal.WaitOne(1000)){ Cancel(output); throw new TimeoutException("USB 写入超时，请重新插入接收器。"); }
            Finish(output);
        }
        void Cancel(Operation op){
            if(!op.Pending) return;
            Native.CancelIoEx(file,op.Block);
            Native.GetOverlappedResult(file,op.Block,out _,true);
            op.Pending=false;
        }
        public void Dispose(){
            Cancel(input); Cancel(output);
            file.Dispose(); input.Dispose(); output.Dispose();
        }
    }
}
