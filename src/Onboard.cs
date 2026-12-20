using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace LogiOffline
{
    internal sealed class OnboardProfile
    {
        public const int StageCount=5;
        public readonly int Number, Sector;
        internal readonly byte[] Original;
        public int DefaultIndex => Original[1];
        public int[] Levels => Enumerable.Range(0,StageCount).Select(i=>(int)BitConverter.ToUInt16(Original,3+2*i)).ToArray();
        public OnboardProfile(int number,int sector,byte[] original) {
            Number=number;
            Sector=sector;
            Original=original;
        }
        public override string ToString() => "配置 "+Number;

        // HID++ 板载区的校验值由前 size-2 个字节计算，末两字节按高位在前保存。
        internal static int Checksum(byte[] data) {
            int crc=0xFFFF;
            for(int i=0;i<data.Length-2;i++) {
                crc^=data[i]<<8;
                for(int j=0;j<8;j++) crc=((crc<<1)^((crc&0x8000)==0 ? 0 : 0x1021))&0xFFFF;
            }
            return crc;
        }
        public static void Check(byte[] data) {
            if(data.Length<16 || Checksum(data)!=(data[data.Length-2]<<8 | data[data.Length-1]))
                throw new InvalidDataException("板载数据校验失败，请重新读取鼠标。");
        }

        internal byte[] Encode(int[] values,int defaultIndex,DpiOptions dpi) {
            if(values==null || values.Length!=StageCount || defaultIndex<0 || defaultIndex>=StageCount)
                throw new ArgumentException("请选择有效的默认档位。");
            Check(Original);
            var output=(byte[])Original.Clone();
            output[1]=(byte)defaultIndex;
            // DPI 数值为小端序。第 2 字节是 DPI Shift 索引，保持不变。
            for(int i=0;i<StageCount;i++) {
                int v=values[i];
                if(Array.IndexOf(dpi.Values,v)<0)
                    throw new ArgumentException("第 "+(i+1)+" 档不在鼠标支持的 DPI 中。");
                output[3+2*i]=(byte)(v&255);
                output[4+2*i]=(byte)(v>>8);
            }
            int crc=Checksum(output);
            output[output.Length-2]=(byte)(crc>>8);
            output[output.Length-1]=(byte)(crc&255);
            return output;
        }
    }

    internal sealed class Onboard
    {
        internal readonly List<OnboardProfile> Profiles=new List<OnboardProfile>();
        internal int Mode,Active,Feature;
        internal int CurrentStage=-1;
        byte[] directory,descriptor;
        internal OnboardProfile Selected => Profiles.FirstOrDefault(p=>p.Sector==Active) ?? Profiles.First();
        static int BigEndian(byte[] b,int at) => b[at]*256+b[at+1];

        static byte[] ReadArea(Protocol io,int slot,int feature,int sector,int size) {
            byte[] data=new byte[size];
            // PRO X 的扇区长 255 字节。最后一次从 239 读取，不能从 240 跨界读取。
            for(int start=0;start<size;start+=16) {
                int offset=Math.Min(start,size-16);
                byte[] part=io.Feature(slot,feature,5,(byte)(sector>>8),(byte)sector,(byte)(offset>>8),(byte)offset);
                if(part.Length!=16) throw new InvalidDataException("板载配置读取不完整。");
                for(int k=offset;k<start;k++)
                    if(data[k]!=part[k-offset]) throw new IOException("配置在读取时发生变化，请刷新。");
                Buffer.BlockCopy(part,0,data,offset,16);
            }
            OnboardProfile.Check(data);
            return data;
        }

        internal static Onboard Read(Protocol io,int slot,DpiOptions dpi) {
            int f=io.Find(slot,0x8100);
            if(f==0) return null;
            var spec=io.Feature(slot,f,0);
            if(spec.Length<10) throw new InvalidDataException("无法确定鼠标板载格式。");
            int size=BigEndian(spec,7),count=spec[3];
            if(spec[0]!=1 || spec[1]<1 || spec[1]>5 || count<1 || count>16 || spec[6]<=count || (size!=255 && size!=256))
                throw new InvalidDataException("该板载配置格式尚不支持。");
            var board=new Onboard {Feature=f,descriptor=spec,Mode=io.Feature(slot,f,2)[0]};
            if(board.Mode!=1 && board.Mode!=2) throw new InvalidDataException("无法确定板载模式。");
            if(board.Mode==1) board.Active=BigEndian(io.Feature(slot,f,4),0);
            byte[] dir=board.directory=ReadArea(io,slot,f,0,size);
            var seen=new HashSet<int>();
            for(int i=0;i<count;i++){
                int sector=BigEndian(dir,i*4);
                if(sector==0xFFFF) break;
                if(sector<=0 || sector>=spec[6] || sector>count || !seen.Add(sector))
                    throw new InvalidDataException("配置目录含无法确认的扇区。");
                if(dir[4*i+2]==0) continue;
                if(dir[4*i+2]!=1) throw new InvalidDataException("配置启用标志无效。");
                var profile=new OnboardProfile(i+1,sector,ReadArea(io,slot,f,sector,size));
                if(profile.DefaultIndex>=OnboardProfile.StageCount ||
                   profile.Levels.Any(level=>!dpi.Values.Contains(level)))
                    throw new InvalidDataException("已保存的 DPI 档位与传感器支持的格式不匹配。");
                board.Profiles.Add(profile);
            }
            if(board.Profiles.Count==0) throw new InvalidDataException("没有已启用的可写用户配置。");
            int[] levels=board.Selected.Levels;
            board.CurrentStage=Array.IndexOf(levels,dpi.Current);
            // 允许多个档位设成相同数值。仅遇到重值时才需要读取当前档位索引。
            if(board.Mode==1 && board.CurrentStage!=Array.LastIndexOf(levels,dpi.Current)){
                int actual=io.Feature(slot,f,11)[0];
                if(actual<levels.Length && levels[actual]==dpi.Current) board.CurrentStage=actual;
            }
            return board;
        }

        static string BackupRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LogiOffline","Backups");
        static string Folder(Receiver r,WirelessDevice d) => Path.Combine(BackupRoot,r.Identity+"-"+d.Identity);
        static string Backup(Receiver receiver,WirelessDevice device,OnboardProfile profile) {
            string root=Folder(receiver,device);
            Directory.CreateDirectory(root);
            string name=DateTime.Now.ToString("yyyyMMdd-HHmmss-fffffff")+"-"+device.Code+"-P"+profile.Number+".bin";
            string path=Path.Combine(root,name);
            using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                file.Write(profile.Original,0,profile.Original.Length);
                file.Flush(true);
            }
            if(!File.ReadAllBytes(path).SequenceEqual(profile.Original)) throw new IOException("原始板载配置备份失败，已中止。");
            return path;
        }

        // 仅提取备份中的档位与默认索引。提交时仍以实机当前配置作底，避免回滚按键等设置。
        internal static OnboardProfile Previous(Receiver receiver,WirelessDevice device,OnboardProfile profile,
                                                  out bool legacy,out DateTime savedAt) {
            string root=Folder(receiver,device);
            string pattern="????????-??????-???????-"+device.Code+"-P"+profile.Number+".bin";
            string path=LastFile(root,pattern);
            legacy=path==null;
            if(legacy) path=LastFile(BackupRoot,pattern);
            if(path==null) throw new IOException("当前配置尚无备份。首次写入新档位时会自动备份。");
            var file=new FileInfo(path);
            if(file.Length!=profile.Original.Length) throw new InvalidDataException("备份格式与当前鼠标不匹配。");
            var bytes=File.ReadAllBytes(path);
            OnboardProfile.Check(bytes);
            var saved=new OnboardProfile(profile.Number,profile.Sector,bytes);
            if(saved.DefaultIndex>=OnboardProfile.StageCount || saved.Levels.Any(v=>!device.Dpi.Values.Contains(v)))
                throw new InvalidDataException("备份包含鼠标不支持的档位，已阻止恢复。");
            savedAt=file.LastWriteTime;
            return saved;
        }
        static string LastFile(string dir,string pattern) {
            if(!Directory.Exists(dir)) return null;
            return Directory.EnumerateFiles(dir,pattern).OrderByDescending(x=>x,StringComparer.Ordinal).FirstOrDefault();
        }

        // 已保存档位可直接切换当前索引，既不修改上电默认档，也不重写扇区。
        internal static int Switch(Receiver receiver,WirelessDevice device,OnboardProfile profile,int index,
                                   out int previous,out int previousIndex) {
            previousIndex=-1;
            var board=device.Board;
            if(!receiver.Devices.Contains(device) || board==null || !board.Profiles.Contains(profile) ||
                index<0 || index>=OnboardProfile.StageCount)
                throw new ArgumentException("请选择当前鼠标的档位。");
            int slot=device.Slot,goal=profile.Levels[index];
            if(board.Mode!=1 || board.Active!=profile.Sector) return Devices.SetDpi(receiver,device,goal,out previous);
            using(var io=new Protocol(receiver.Port)) {
                Devices.Recheck(io,receiver);
                int f=io.Find(slot,0x8100),sensor=io.Find(slot,0x2201);
                if(f==0 || sensor==0 || io.Feature(slot,f,2)[0]!=1 || BigEndian(io.Feature(slot,f,4),0)!=profile.Sector)
                    throw new IOException("鼠标模式或当前配置已改变，请刷新。");
                ConfirmArea(io,slot,f,profile.Sector,profile.Original);
                int rawIndex=io.Feature(slot,f,11)[0];
                int before=DpiOptions.ReadCurrent(io,slot,sensor);
                if(Array.IndexOf(device.Dpi.Values,before)<0)
                    throw new IOException("无法确认原始 DPI，已取消切换。");
                previous=before;
                if(rawIndex<OnboardProfile.StageCount) previousIndex=rawIndex;
                if(rawIndex!=index) {
                    io.MemoryRequest(slot,f,12,(byte)index);
                    Thread.Sleep(100);
                    if(io.Feature(slot,f,11)[0]!=index)
                        throw new IOException("鼠标未切换到第 "+(index+1)+" 档，请刷新后重试。");
                }
                // 手动调速后，当前档号与传感器数值可能不一致。只在档号核对通过后同步实际 DPI。
                int actual=DpiOptions.ReadCurrent(io,slot,sensor);
                if(actual!=goal) {
                    actual=Devices.SetSensor(io,slot,goal,out _);
                    if(io.Feature(slot,f,11)[0]!=index)
                        throw new IOException("当前为 "+actual+" DPI，但鼠标档号已变化，请刷新。");
                }
                return actual;
            }
        }

        static void Commit(Protocol io,int slot,int f,int sector,byte[] bytes) {
            OnboardProfile.Check(bytes);
            io.MemoryRequest(slot,f,6,(byte)(sector>>8),(byte)sector,0,0,(byte)(bytes.Length>>8),(byte)bytes.Length);
            // 长报告固定装载 16 字节。最后一帧仅前面声明的扇区长度有效。
            for(int i=0;i<bytes.Length;i+=16) {
                var part=new byte[16];
                Buffer.BlockCopy(bytes,i,part,0,Math.Min(16,bytes.Length-i));
                io.MemoryRequest(slot,f,7,part);
            }
            io.MemoryRequest(slot,f,8);
        }

        static void ConfirmArea(Protocol io,int slot,int f,int sector,byte[] expected) {
            if(!ReadArea(io,slot,f,sector,expected.Length).SequenceEqual(expected))
                throw new InvalidDataException("板载配置与要保存的数据不一致。");
        }

        static void Activate(Protocol io,int slot,int f,int sector,int defaultIndex,int value) {
            io.MemoryRequest(slot,f,3,(byte)(sector>>8),(byte)sector);
            Thread.Sleep(120);
            if(io.Feature(slot,f,2)[0]!=1 || BigEndian(io.Feature(slot,f,4),0)!=sector)
                throw new IOException("选中的板载配置未生效，请检查 G HUB 是否正在控制鼠标。");
            int sensor=io.Find(slot,0x2201);
            if(sensor==0) throw new IOException("无法确认传感器的实际分辨率。");
            var actual=DpiOptions.ReadCurrent(io,slot,sensor);
            if(actual!=value || io.Feature(slot,f,11)[0]!=defaultIndex) {
                io.MemoryRequest(slot,f,12,(byte)defaultIndex);
                Thread.Sleep(100);
            }
        }

        internal static string Save(Receiver receiver,WirelessDevice device,OnboardProfile selected,int[] values,int defaultIndex) {
            Onboard previous=device.Board;
            if(!receiver.Devices.Contains(device) || previous==null || !previous.Profiles.Contains(selected))
                throw new ArgumentException("请选择当前鼠标的板载配置。");
            int slot=device.Slot;
            string backup=null;
            bool confirmed=false;
            byte[] image;
            int goal;
            try {
                using(var io=new Protocol(receiver.Port)) {
                    Devices.Recheck(io,receiver);
                    var dpi=DpiOptions.Query(io,slot);
                    if(dpi==null) throw new IOException("无法读取鼠标的 DPI 范围。");
                    var board=Read(io,slot,dpi);
                    var current=board?.Profiles.SingleOrDefault(p=>p.Sector==selected.Sector);
                    if(current==null || board.Mode!=previous.Mode || board.Active!=previous.Active ||
                       !board.directory.SequenceEqual(previous.directory) || !board.descriptor.SequenceEqual(previous.descriptor) ||
                       !current.Original.SequenceEqual(selected.Original))
                        throw new IOException("板载配置已变化，请刷新后重新编辑。");
                    image=current.Encode(values,defaultIndex,dpi);
                    goal=values[defaultIndex];
                    bool changed=!image.SequenceEqual(current.Original);
                    if(!changed && board.Mode==1 && board.Active==current.Sector && dpi.Current==goal)
                        return "已在使用这份配置，未重复写入闪存。";
                    if(changed) backup=Backup(receiver,device,current);
                    int f=board.Feature;
                    if(board.Mode==2) {
                        io.MemoryRequest(slot,f,1,1);
                        Thread.Sleep(120);
                        if(io.Feature(slot,f,2)[0]!=1)
                            throw new IOException("无法启用板载模式，请先退出 G HUB。");
                    }
                    if(changed) {
                        ConfirmArea(io,slot,f,current.Sector,current.Original);
                        Commit(io,slot,f,current.Sector,image);
                        Thread.Sleep(120);
                        ConfirmArea(io,slot,f,current.Sector,image);
                    }
                    confirmed=true;
                    Activate(io,slot,f,current.Sector,defaultIndex,goal);
                }
                // 重新打开通道，以设备真实存储、实际生效档位和传感器回读作为结果。
                using(var io=new Protocol(receiver.Port)) {
                    Devices.Recheck(io,receiver);
                    var dpi=DpiOptions.Query(io,slot);
                    if(dpi==null) throw new IOException("无法读取传感器。");
                    var board=Read(io,slot,dpi);
                    var final=board?.Profiles.SingleOrDefault(p=>p.Sector==selected.Sector);
                    if(final==null || !final.Original.SequenceEqual(image) || !board.directory.SequenceEqual(previous.directory) ||
                       board.Mode!=1 || board.Active!=selected.Sector || io.Feature(slot,board.Feature,11)[0]!=defaultIndex ||
                       dpi.Current!=goal) throw new IOException("默认档位或当前 DPI 未通过回读，请刷新核对。");
                }
                return "板载配置 "+selected.Number+" 已核验，默认第 "+(defaultIndex+1)+" 档，"+goal+" DPI。";
            } catch(Exception e) when(e is IOException || e is InvalidDataException || e is TimeoutException) {
                string message=confirmed ? "板载内容已核验，但应用状态未确认。" : "未确认保存成功。";
                throw new IOException(message+e.Message+(backup==null?"":"  原始备份在 "+backup),e);
            }
        }
    }
}
