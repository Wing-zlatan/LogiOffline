#include "HIDPP.h"
#ifdef _MSC_VER
#include <vcruntime_string.h>
__declspec(dllimport) uint64_t __stdcall GetTickCount64(void);
__declspec(dllimport) void __stdcall Sleep(unsigned long);
static int64_t nowMS(void){return (int64_t)GetTickCount64();}
static void pauseMS(unsigned n){Sleep(n);}
#else
#include <string.h>
#include <time.h>
#include <unistd.h>
static int64_t nowMS(void){
    struct timespec t;
    clock_gettime(CLOCK_MONOTONIC,&t);
    return t.tv_sec*1000LL+t.tv_nsec/1000000;
}
static void pauseMS(unsigned n){usleep(n*1000);}
#endif

#define TRY(call) do { int rc_=(call); if(rc_!=0) return rc_; } while(0)
static unsigned word(const uint8_t *b){return (unsigned)b[0]*256+b[1];}
static uint32_t serial(const uint8_t *b){return (word(b)<<16)|word(b+2);}
bool lo_unifying(int pid){return pid==0xC52B || pid==0xC532;}
bool lo_supported(int pid){
    const int types[]={0xC547,0xC539,0xC53A,0xC53D,0xC53F,0xC541,0xC545,0xC54D};
    for(unsigned i=0;i<sizeof types/sizeof types[0];i++) if(pid==types[i]) return true;
    return lo_unifying(pid);
}

static void event(LOWire *w,const uint8_t *p){
    if(p[1]==255 && p[2]==0x4A) w->pairingEvent=(p[3]&1)?1:2+p[4];
}

// 接收器寄存器与外设特性共用管理接口。核对设备、地址、索引和软件编号，过滤并行请求。
static int request(LOWire *w,int slot,int cmd,int addr,const uint8_t *v,int count,
                   uint8_t *out,int need,int timeout){
    if(slot<1 || slot>255 || count<0 || count>16 || need>16) return LO_INVALID;
    int length=count>3?20:7;
    uint8_t q[20]={(uint8_t)(length==20?0x11:0x10),(uint8_t)slot,(uint8_t)cmd,(uint8_t)addr},p[20];
    if(count) memcpy(q+4,v,count);
    for(int i=0;i<64;i++){
        int got=w->recv(w->context,p,0);
        if(got<0) return got;
        if(!got) break;
        event(w,p);
    }
    TRY(w->send(w->context,q,length));
    int64_t stop=nowMS()+timeout;
    while(1){
        int remaining=(int)(stop-nowMS());
        if(remaining<1) return LO_TIMEOUT;
        int n=w->recv(w->context,p,remaining);
        if(n<=0) return n?n:LO_TIMEOUT;
        if(n!=7 && n!=20) return LO_IO;
        event(w,p);
        if(p[1]!=slot) continue;
        if((p[2]==0x8F || p[2]==0xFF) && p[3]==cmd && p[4]==addr)
            return p[2]==0xFF?256+p[5]:(p[5]?p[5]:LO_IO);
        if(p[2]!=cmd || p[3]!=addr) continue;
        if(cmd==0x83 && addr==0xB5 && p[4]!=q[4]) continue;
        if(cmd==0 && (addr>>4)==1 && p[6]!=q[6]) continue;
        if(n-4<need) return LO_IO;
        if(out){memset(out,0,16);memcpy(out,p+4,n-4);}
        return 0;
    }
}
static int feature(LOWire *w,int slot,int f,int fn,const uint8_t *a,int n,uint8_t *out,int need){
    return request(w,slot,f,(fn<<4)|8|(++w->sequence&7),a,n,out,need,n>=6 || fn==8?3000:1100);
}
static int get(LOWire *w,int slot,int f,int fn,uint8_t *out,int need){
    return feature(w,slot,f,fn,NULL,0,out,need);
}
static int lookup(LOWire *w,int slot,int featureID){
    uint8_t out[16],a[]={(uint8_t)(featureID>>8),(uint8_t)featureID};
    int status=feature(w,slot,0,0,a,2,out,1);
    return status?0:out[0];
}
static int info(LOWire *w,int sub,uint8_t *data){
    uint8_t arg=(uint8_t)sub;
    return request(w,255,0x83,0xB5,&arg,1,data,16,900);
}
static int counts(LOWire *w,uint8_t *out){
    return request(w,255,0x81,2,NULL,0,out,3,900);
}
static int table(LOWire *w,int pid,LOReceiver *r){
    if(!lo_supported(pid)) return LO_UNSUPPORTED;
    memset(r,0,sizeof *r);
    uint8_t data[16];
    TRY(info(w,3,data));
    r->pid=pid; r->serial=serial(data+1); r->capacity=data[6];
    if(r->capacity<1 || r->capacity>LO_SLOTS) return LO_INVALID;
    TRY(counts(w,data));
    r->remaining=data[2]>=5?data[2]-5:-1;
    int expected=data[1];
    for(int slot=1;slot<=r->capacity;slot++){
        int rc=info(w,0x1F+slot,data);
        if(rc==3 || rc==8 || (rc==9 && !lo_unifying(pid))) continue;
        if(rc) return rc;
        int model=(int)word(data+3);
        if(!model || model==65535) continue;
        LODevice *d=&r->devices[r->paired++];
        d->slot=slot; d->model=model; d->kind=data[7]&15; d->battery=-1;
        memcpy(d->name,"Logitech",9);
        rc=info(w,0x3F+slot,data);
        if(!rc && data[1]>0 && data[1]<=14) {
            memcpy(d->name,data+2,data[1]);
            d->name[data[1]]=0;
        }else if(rc && rc!=2 && rc!=3 && rc!=9) return rc;
        TRY(info(w,0x2F+slot,data));
        d->serial=serial(data+1);
    }
    return expected==r->paired?0:LO_CHANGED;
}
static bool sameDevice(const LODevice *a,const LODevice *b){
    return a->slot==b->slot && a->model==b->model && a->serial==b->serial;
}
static int check(LOWire *w,const LOReceiver *r,LOReceiver *again){
    TRY(table(w,r->pid,again));
    if(again->serial!=r->serial || again->paired!=r->paired || again->capacity!=r->capacity) return LO_CHANGED;
    for(int i=0;i<r->paired;i++) if(!sameDevice(&r->devices[i],&again->devices[i])) return LO_CHANGED;
    return 0;
}

int lo_index(const LODevice *d,int dpi){
    for(int i=0;i<d->levelCount;i++) if(d->levels[i]==dpi) return i;
    return -1;
}
int lo_step(const LODevice *d,int value,int direction){
    if(!d->levelCount) return value;
    if(direction>0){
        for(int i=0;i<d->levelCount;i++) if(d->levels[i]>value) return d->levels[i];
        return d->levels[d->levelCount-1];
    }
    for(int i=d->levelCount-1;i>=0;i--) if(d->levels[i]<value) return d->levels[i];
    return d->levels[0];
}
static int current(LOWire *w,LODevice *d){
    uint8_t data[16];
    TRY(get(w,d->slot,d->sensor,2,data,5));
    if(data[0]) return LO_INVALID;
    d->current=(int)word(data+1);
    if(!d->current) d->current=(int)word(data+3);
    return lo_index(d,d->current)<0?LO_INVALID:0;
}
static int sensor(LOWire *w,LODevice *d){
    d->sensor=lookup(w,d->slot,0x2201);
    if(!d->sensor) return LO_UNSUPPORTED;
    uint8_t data[16];
    TRY(get(w,d->slot,d->sensor,1,data,16));
    if(data[0]) return LO_INVALID;
    int n=0,previous=0;
    for(int i=1;i<15;i+=2){
        int value=(int)word(data+i);
        if(!value) break;
        if((value&0xE000)==0xE000){
            int step=value&0x1FFF;
            i+=2;
            if(!previous || !step || i>=15) return LO_INVALID;
            int max=(int)word(data+i);
            if(max<=previous || (max-previous)%step) return LO_INVALID;
            while(previous<max){
                if(n>=LO_LEVELS) return LO_UNSUPPORTED;
                previous+=step; d->levels[n++]=previous;
            }
        }else{
            if(n>=LO_LEVELS || value<=previous) return LO_INVALID;
            d->levels[n++]=previous=value;
        }
    }
    if(!n) return LO_UNSUPPORTED;
    d->levelCount=n;
    int rc=current(w,d);
    if(rc) d->levelCount=0;
    return rc;
}

static uint16_t checksum(const uint8_t *b,int size){
    uint16_t crc=0xFFFF;
    for(int i=0;i<size-2;i++){
        crc^=(uint16_t)b[i]<<8;
        for(int j=0;j<8;j++) crc=(uint16_t)((crc<<1)^((crc&0x8000)?0x1021:0));
    }
    return crc;
}
static int area(LOWire *w,int slot,int f,int sector,int size,uint8_t *data){
    if(size!=255 && size!=256) return LO_UNSUPPORTED;
    // 最后一次读取向前对齐至扇区末尾，核对 255 字节格式的交叠字节。
    for(int pos=0;pos<size;pos+=16){
        int at=pos+16>size?size-16:pos;
        uint8_t param[]={(uint8_t)(sector>>8),(uint8_t)sector,(uint8_t)(at>>8),(uint8_t)at},chunk[16];
        TRY(feature(w,slot,f,5,param,4,chunk,16));
        if(at<pos && memcmp(data+at,chunk,(size_t)(pos-at))) return LO_CHANGED;
        memcpy(data+at,chunk,16);
    }
    return word(data+size-2)==checksum(data,size)?0:LO_CHECK;
}
int lo_decode(const LODevice *d,const uint8_t *bytes,int n,LOProfile *p){
    if((n!=255 && n!=256) || n!=d->board.size || word(bytes+n-2)!=checksum(bytes,n)) return LO_CHECK;
    if(bytes[1]>=LO_STAGES) return LO_INVALID;
    for(int i=0;i<LO_STAGES;i++){
        int value=bytes[3+2*i]+256*bytes[4+2*i];
        if(lo_index(d,value)<0) return LO_INVALID;
        p->dpi[i]=value;
    }
    p->defaultIndex=bytes[1];
    if(p->raw!=bytes) memcpy(p->raw,bytes,(size_t)n);
    return 0;
}
int lo_encode(const LODevice *d,const LOProfile *p,const int *values,int selected,uint8_t *bytes){
    int n=d->board.size;
    if(n!=255 && n!=256) return LO_UNSUPPORTED;
    if(selected<0 || selected>=LO_STAGES || word(p->raw+n-2)!=checksum(p->raw,n)) return LO_INVALID;
    memcpy(bytes,p->raw,(size_t)n);
    bytes[1]=(uint8_t)selected;
    for(int i=0;i<LO_STAGES;i++){
        if(lo_index(d,values[i])<0) return LO_INVALID;
        bytes[3+2*i]=(uint8_t)values[i]; bytes[4+2*i]=(uint8_t)(values[i]>>8);
    }
    int crc=checksum(bytes,n);
    bytes[n-2]=(uint8_t)(crc>>8);bytes[n-1]=(uint8_t)crc;
    return 0;
}
static int readBoard(LOWire *w,LODevice *d){
    LOBoard *b=&d->board;
    int f=b->feature=lookup(w,d->slot,0x8100);
    if(!f) return LO_UNSUPPORTED;
    uint8_t out[16];
    TRY(get(w,d->slot,f,0,b->descriptor,10));
    uint8_t *meta=b->descriptor;
    b->size=(int)word(meta+7);
    if(meta[0]!=1 || meta[1]<1 || meta[1]>5 || meta[3]<1 || meta[3]>LO_PROFILES || meta[6]<=meta[3])
        return LO_UNSUPPORTED;
    TRY(get(w,d->slot,f,2,out,1)); b->mode=out[0];
    if(b->mode==1){
        TRY(get(w,d->slot,f,4,out,2));b->active=(int)word(out);
    }else if(b->mode!=2) return LO_UNSUPPORTED;
    TRY(area(w,d->slot,f,0,b->size,b->directory));
    int enabled=0,seen=0;
    for(int i=0;i<meta[3];i++){
        const uint8_t *rec=b->directory+4*i;
        int sector=(int)word(rec);
        if(sector==65535) break;
        if(sector<=0 || sector>meta[3] || (seen&(1<<sector)) || rec[2]>1) return LO_INVALID;
        seen|=1<<sector;
        if(!rec[2]) continue;
        LOProfile *p=&b->profiles[enabled];
        p->number=i+1; p->sector=sector;
        TRY(area(w,d->slot,f,sector,b->size,p->raw));
        TRY(lo_decode(d,p->raw,b->size,p));
        if(b->active==sector) b->chosen=enabled;
        enabled++;
    }
    if(!enabled) return LO_UNSUPPORTED;
    b->count=enabled;
    return 0;
}
static void inspect(LOWire *w,LODevice *d){
    int slot=d->slot;
    uint8_t data[16],nonce[]={0,0,(uint8_t)nowMS()};
    int rc=feature(w,slot,0,1,nonce,3,data,3);
    if(rc){d->online=rc==1;return;}
    d->online=true;
    if(d->kind==2 || d->kind==8){
        int probe=sensor(w,d);
        d->boardError=probe?probe:readBoard(w,d);
    }
    int f=lookup(w,slot,0x1004),fn=f?1:0;
    if(!f) f=lookup(w,slot,0x1000);
    if(f && !get(w,slot,f,fn,data,3) && data[0]>0 && data[0]<=100 && data[2]<5){
        d->battery=data[0];
        d->charging=data[2]==1 || data[2]==2 || data[2]==4;
    }
    f=lookup(w,slot,5);
    if(f && !get(w,slot,f,0,data,1) && data[0] && data[0]<=96){
        int length=data[0];
        char name[100]={0};
        for(int offset=0;offset<length;offset+=16){
            uint8_t pos=(uint8_t)offset;
            if(feature(w,slot,f,1,&pos,1,data,16)) return;
            memcpy(name+offset,data,length-offset<16?(size_t)(length-offset):16);
        }
        memcpy(d->name,name,(size_t)length+1);
    }
}
int lo_read(LOWire *w,int pid,LOReceiver *r){
    TRY(table(w,pid,r));
    for(int i=0;i<r->paired;i++) inspect(w,&r->devices[i]);
    return 0;
}

static int verifyArea(LOWire *w,const LODevice *d,int sector,const uint8_t *expected){
    uint8_t data[256];
    TRY(area(w,d->slot,d->board.feature,sector,d->board.size,data));
    return memcmp(data,expected,(size_t)d->board.size)?LO_CHANGED:0;
}
int lo_temporary(LOWire *w,const LOReceiver *r,int index,int stage,int dpi){
    if(index<0 || index>=r->paired || stage< -1 || stage>=LO_STAGES) return LO_INVALID;
    LOReceiver fresh;
    TRY(check(w,r,&fresh));
    LODevice *d=&fresh.devices[index];
    const LODevice *old=&r->devices[index];
    if(!old->levelCount || !old->online) return LO_UNSUPPORTED;
    TRY(sensor(w,d));
    if(lo_index(d,dpi)<0) return LO_INVALID;
    if(stage>=0 && old->board.count && old->board.mode==1){
        TRY(readBoard(w,d));
        int f=d->board.feature;
        const LOProfile *profile=&d->board.profiles[d->board.chosen];
        if(d->board.mode!=1 || d->board.active!=old->board.active || profile->sector!=d->board.active ||
           profile->dpi[stage]!=dpi) return LO_CHANGED;
        uint8_t select=(uint8_t)stage,out[16];
        TRY(feature(w,d->slot,f,12,&select,1,NULL,0));
        pauseMS(110);
        TRY(get(w,d->slot,f,11,out,1));
        if(out[0]!=stage) return LO_CHECK;
    }else if(d->current!=dpi){
        uint8_t value[]={0,(uint8_t)(dpi>>8),(uint8_t)dpi};
        TRY(feature(w,d->slot,d->sensor,3,value,3,NULL,0));
        pauseMS(130);
    }
    TRY(current(w,d));
    return d->current==dpi?0:LO_CHECK;
}

static int flash(LOWire *w,const LODevice *d,int sector,const uint8_t *bytes){
    int size=d->board.size,f=d->board.feature;
    if(sector<1 || sector>LO_PROFILES || (size!=255 && size!=256) ||
       checksum(bytes,size)!=word(bytes+size-2)) return LO_INVALID;
    uint8_t header[]={0,(uint8_t)sector,0,0,(uint8_t)(size>>8),(uint8_t)size};
    TRY(feature(w,d->slot,f,6,header,6,NULL,0));
    // 所有块必须顺序确认。超时不能重发某个块。
    for(int i=0;i<size;i+=16){
        uint8_t chunk[16]={0};
        memcpy(chunk,bytes+i,size-i<16?(size_t)(size-i):16);
        TRY(feature(w,d->slot,f,7,chunk,16,NULL,0));
    }
    TRY(get(w,d->slot,f,8,NULL,0));
    pauseMS(150);
    return verifyArea(w,d,sector,bytes);
}

static int activate(LOWire *w,LODevice *d,int sector,int index,int goal){
    uint8_t target[]={0,(uint8_t)sector},out[16],stage=(uint8_t)index;
    int f=d->board.feature;
    TRY(feature(w,d->slot,f,3,target,2,NULL,0));
    pauseMS(140);
    TRY(get(w,d->slot,f,2,out,1));
    if(out[0]!=1) return LO_CHANGED;
    TRY(get(w,d->slot,f,4,out,2));
    if((int)word(out)!=sector) return LO_CHANGED;
    TRY(get(w,d->slot,f,11,out,1));
    TRY(current(w,d));
    if(out[0]!=index || d->current!=goal){
        TRY(feature(w,d->slot,f,12,&stage,1,NULL,0));
        pauseMS(120);
    }
    TRY(get(w,d->slot,f,11,out,1));
    TRY(current(w,d));
    return out[0]==index && d->current==goal?0:LO_CHECK;
}

int lo_save(LOWire *w,const LOReceiver *r,int index,int profile,const int *values,int selected,LOBackup backup,void *context){
    if(index<0 || index>=r->paired) return LO_INVALID;
    const LOBoard *old=&r->devices[index].board;
    if(profile<0 || profile>=old->count || !backup) return LO_INVALID;
    LOReceiver readback;
    TRY(check(w,r,&readback));
    LODevice *d=&readback.devices[index];
    TRY(sensor(w,d));
    TRY(readBoard(w,d));
    LOBoard *b=&d->board;
    if(b->count!=old->count || b->active!=old->active || b->mode!=old->mode ||
       memcmp(b->descriptor,old->descriptor,16) || memcmp(b->directory,old->directory,256) ||
       memcmp(b->profiles[profile].raw,old->profiles[profile].raw,256)) return LO_CHANGED;
    const LOProfile *p=&b->profiles[profile];
    uint8_t bytes[256];
    TRY(lo_encode(d,p,values,selected,bytes));
    bool edited=memcmp(bytes,p->raw,(size_t)b->size)!=0;
    int sector=p->sector;
    if(edited && !backup(context,p->raw,b->size)) return LO_BACKUP;
    if(b->mode==2){
        uint8_t mode=1,out[16];
        TRY(feature(w,d->slot,b->feature,1,&mode,1,NULL,0));
        pauseMS(140);
        TRY(get(w,d->slot,b->feature,2,out,1));
        if(out[0]!=1) return LO_CHANGED;
    }
    if(edited){
        TRY(verifyArea(w,d,sector,p->raw));
        TRY(flash(w,d,sector,bytes));
    }
    // 先核验存储再切档，防止把“已保存但未生效”误报为成功。
    if(activate(w,d,sector,selected,values[selected])) return LO_WRITTEN;
    TRY(verifyArea(w,d,sector,bytes));
    return verifyArea(w,d,0,old->directory);
}

static int pairAction(LOWire *w,int action,int device,int seconds){
    uint8_t a[]={(uint8_t)action,(uint8_t)device,(uint8_t)seconds};
    return request(w,255,0x80,0xB2,a,3,NULL,0,1500);
}
static bool present(const LOReceiver *r,const LODevice *d){
    for(int i=0;i<r->paired;i++) if(sameDevice(&r->devices[i],d)) return true;
    return false;
}
int lo_pair(LOWire *w,const LOReceiver *r,LOProgress progress,void *context){
    LOReceiver observed;
    TRY(check(w,r,&observed));
    if(observed.paired>=observed.capacity || !observed.remaining) return LO_FULL;
    if(!progress(context,30)) return LO_CANCEL;
    w->pairingEvent=0;
    int rc=pairAction(w,1,0,30);
    if(rc>0) return rc;
    int64_t start=nowMS(),nextPoll=start+850;
    int previous=30;
    while(!rc && w->pairingEvent<2 && nowMS()-start<30000){
        int seconds=30-(int)((nowMS()-start)/1000);
        if(!progress(context,seconds==previous?-1:seconds)){rc=LO_CANCEL;break;}
        previous=seconds;
        uint8_t p[20];
        int got=w->recv(w->context,p,110);
        if(got<0){rc=got;break;}
        if(got) event(w,p);
        if(nowMS()>=nextPoll && w->pairingEvent<2){
            uint8_t c[16];
            rc=counts(w,c);
            if(rc==7) rc=0;
            else if(!rc && c[1]!=r->paired) break;
            nextPoll=nowMS()+1000;
        }
    }
    if(w->pairingEvent<2 && pairAction(w,2,0,0)) return LO_PAIR_CLOSE;
    if(rc && rc!=LO_CANCEL) return rc;
    pauseMS(250);
    TRY(table(w,r->pid,&observed));
    if(observed.serial!=r->serial) return LO_CHANGED;
    for(int i=0;i<r->paired;i++) if(!present(&observed,&r->devices[i])) return LO_CHANGED;
    if(observed.paired==r->paired+1) return 0;
    if(observed.paired!=r->paired) return LO_CHANGED;
    return rc?rc:LO_NO_NEW;
}
int lo_remove(LOWire *w,const LOReceiver *r,int index){
    if(index<0 || index>=r->paired) return LO_INVALID;
    LOReceiver observed;
    TRY(check(w,r,&observed));
    if(!observed.remaining) return LO_FULL;
    TRY(pairAction(w,3,r->devices[index].slot,0));
    pauseMS(280);
    TRY(table(w,r->pid,&observed));
    if(observed.serial!=r->serial || observed.paired!=r->paired-1) return LO_CHANGED;
    for(int i=0;i<r->paired;i++) if(present(&observed,&r->devices[i])!=(i!=index)) return LO_CHANGED;
    return 0;
}
