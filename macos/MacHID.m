#import "MacHID.h"
#import <IOKit/hid/IOHIDManager.h>
#import <IOKit/hid/IOHIDKeys.h>
#import <IOKit/IOKitLib.h>
#include <string.h>

typedef struct {
    IOHIDDeviceRef shortDevice,longDevice;
    uint8_t buffers[2][1024], queue[32][20],lengths[32];
    int head, count, error;
} Channel;

static int errorCode(IOReturn err) {
    if(err==kIOReturnNotPermitted || err==kIOReturnNotPrivileged) return LO_DENIED;
    if(err==kIOReturnExclusiveAccess || err==kIOReturnBusy) return LO_BUSY;
    return err==kIOReturnSuccess?0:LO_IO;
}
static void report(void *ctx,IOReturn result,void *sender,IOHIDReportType type,
                   uint32_t reportID,uint8_t *bytes,CFIndex length) {
    (void)sender;
    Channel *channel=ctx;
    if(result){channel->error=errorCode(result);return;}
    if(type!=kIOHIDReportTypeInput || (reportID!=0x10 && reportID!=0x11)) return;
    int n=reportID==0x10?7:20;
    // macOS 的部分设备回调把报告编号从有效载荷分离。
    if(length!=n-1 && (length<n || bytes[0]!=reportID)) return;
    if(channel->count>=32){channel->error=LO_IO;return;}
    int i=(channel->head+channel->count)%32;
    channel->lengths[i]=(uint8_t)n;
    channel->queue[i][0]=(uint8_t)reportID;
    memcpy(channel->queue[i]+1,bytes+(length==n-1?0:1),(size_t)n-1);
    channel->count++;
}
static int transmit(void *ctx,const uint8_t *packet,int length){
    Channel *channel=ctx;
    IOHIDDeviceRef device=length==7?channel->shortDevice:channel->longDevice;
    if(!device) return LO_UNSUPPORTED;
    return errorCode(IOHIDDeviceSetReport(device,kIOHIDReportTypeOutput,packet[0],packet,length));
}
static int receive(void *ctx,uint8_t *packet,int timeout){
    Channel *channel=ctx;
    CFAbsoluteTime deadline=CFAbsoluteTimeGetCurrent()+timeout/1000.0;
    while(!channel->count && !channel->error){
        CFTimeInterval remaining=deadline-CFAbsoluteTimeGetCurrent();
        if(remaining<=0) return 0;
        SInt32 status=CFRunLoopRunInMode(kCFRunLoopDefaultMode,remaining,true);
        if(status==kCFRunLoopRunFinished || status==kCFRunLoopRunStopped) return LO_IO;
    }
    if(channel->error) return channel->error;
    int n=channel->lengths[channel->head];
    memcpy(packet,channel->queue[channel->head],(size_t)n);
    channel->head=(channel->head+1)%32;
    channel->count--;
    return n;
}

static uint32_t number(IOHIDDeviceRef device, CFStringRef key) {
    id property=(__bridge id)IOHIDDeviceGetProperty(device,key);
    return [property isKindOfClass:NSNumber.class] ? [property unsignedIntValue] : 0;
}
static int channels(IOHIDDeviceRef device) {
    int mask=0;
    NSArray *elements=CFBridgingRelease(IOHIDDeviceCopyMatchingElements(device,NULL,0));
    for(id value in elements) {
        IOHIDElementRef item=(__bridge IOHIDElementRef)value;
        if(IOHIDElementGetType(item)!=kIOHIDElementTypeOutput) continue;
        uint32_t reportID=IOHIDElementGetReportID(item);
        if(reportID==0x10) mask|=1;
        if(reportID==0x11) mask|=2;
    }
    return mask;
}

// 回调与等待始终位于同一工作线程。只打开厂商自定义的 HID++ 接口，允许系统共享。
static int session(NSArray *devices,int (^op)(LOWire *)){
    Channel ch={0};
    for(id value in devices){
        IOHIDDeviceRef dev=(__bridge IOHIDDeviceRef)value;
        int mask=channels(dev);
        if(mask&1) ch.shortDevice=dev;
        if(mask&2) ch.longDevice=dev;
        if(mask==3) break;
    }
    if(!ch.shortDevice || !ch.longDevice) return LO_UNSUPPORTED;
    IOHIDDeviceRef handles[]={ch.shortDevice,ch.longDevice};
    int opened=0,rc=0;
    CFRunLoopRef loop=CFRunLoopGetCurrent();
    for(int i=0;i<(handles[0]==handles[1]?1:2);i++){
        IOHIDDeviceRef dev=handles[i];
        if(number(dev,CFSTR(kIOHIDMaxInputReportSizeKey))>sizeof ch.buffers[i]){rc=LO_UNSUPPORTED;break;}
        rc=errorCode(IOHIDDeviceOpen(dev,kIOHIDOptionsTypeNone));
        if(rc) break;
        opened++;
        IOHIDDeviceRegisterInputReportCallback(dev,ch.buffers[i],sizeof ch.buffers[i],report,&ch);
        IOHIDDeviceScheduleWithRunLoop(dev,loop,kCFRunLoopDefaultMode);
    }
    if(!rc){
        LOWire wire={&ch,transmit,receive,arc4random_uniform(8),0};
        rc=op(&wire);
    }
    for(int i=0;i<opened;i++){
        IOHIDDeviceRegisterInputReportCallback(handles[i],ch.buffers[i],sizeof ch.buffers[i],NULL,&ch);
        IOHIDDeviceUnscheduleFromRunLoop(handles[i],loop,kCFRunLoopDefaultMode);
        IOHIDDeviceClose(handles[i],kIOHIDOptionsTypeNone);
    }
    return rc;
}

static NSString *identifier(int pid,uint32_t loc) {
    return [NSString stringWithFormat:@"%04X-%08X",pid,loc];
}
static int enumerate(LOUSB *target,NSMutableArray<LOUSB *> *found,int (^op)(LOWire *)){
    IOHIDManagerRef manager=IOHIDManagerCreate(kCFAllocatorDefault,kIOHIDOptionsTypeNone);
    if(!manager) return LO_IO;
    NSArray *match=@[
        @{@kIOHIDVendorIDKey:@0x046D, @kIOHIDDeviceUsagePageKey:@0xFF00},
        @{@kIOHIDVendorIDKey:@0x046D, @kIOHIDDeviceUsagePageKey:@0xFF43}
    ];
    IOHIDManagerSetDeviceMatchingMultiple(manager,(__bridge CFArrayRef)match);
    NSSet *set=CFBridgingRelease(IOHIDManagerCopyDevices(manager));
    NSMutableDictionary<NSString *,NSMutableArray *> *groups=[NSMutableDictionary dictionary];
    NSMutableDictionary<NSString *,LOUSB *> *ports=[NSMutableDictionary dictionary];
    for(id obj in set){
        IOHIDDeviceRef dev=(__bridge IOHIDDeviceRef)obj;
        int pid=(int)number(dev,CFSTR(kIOHIDProductIDKey));
        if(!lo_supported(pid) || number(dev,CFSTR(kIOHIDPrimaryUsagePageKey))<0xFF00) continue;
        NSString *transport=(__bridge NSString *)IOHIDDeviceGetProperty(dev,CFSTR(kIOHIDTransportKey));
        if(![transport isEqualToString:@"USB"]) continue;
        uint32_t loc=number(dev,CFSTR(kIOHIDLocationIDKey));
        if(!loc) continue;
        NSString *key=identifier(pid,loc);
        if(!groups[key]){
            groups[key]=[NSMutableArray array];
            LOUSB *port=[LOUSB new]; port->info.pid=pid;port.location=loc;
            ports[key]=port;
        }
        [groups[key] addObject:obj];
    }
    int result=0;
    if(target){
        NSArray *devices=groups[target.key];
        result=devices?session(devices,op):LO_CHANGED;
    }else{
        for(NSString *key in [ports.allKeys sortedArrayUsingSelector:@selector(compare:)]){
            LOUSB *port=ports[key];
            int pid=port->info.pid;
            port.result=session(groups[key],^int(LOWire *wire){return lo_read(wire,pid,&port->info);});
            port->info.pid=pid;
            [found addObject:port];
        }
    }
    CFRelease(manager);
    return result;
}
@implementation LOUSB
- (NSString *)key {return identifier(info.pid,_location);}
- (NSString *)family {return lo_unifying(info.pid)?@"Unifying 优联":@"LIGHTSPEED";}
+ (NSArray<LOUSB *> *)scan:(int *)status {
    NSMutableArray *list=[NSMutableArray array];
    *status=enumerate(nil,list,nil);
    return [list sortedArrayUsingComparator:^NSComparisonResult(LOUSB *a,LOUSB *b){
        if(lo_unifying(a->info.pid)!=lo_unifying(b->info.pid))
            return lo_unifying(a->info.pid)?NSOrderedDescending:NSOrderedAscending;
        return [a.key compare:b.key];
    }];
}
- (int)access:(int (^)(LOWire *))block {return enumerate(self,nil,block);}
@end

@interface LOUSBWatcher ()
@property(copy) void (^handler)(void);
@end
static void usbEvent(void *ctx,io_iterator_t iterator) {
    bool detected=false;
    io_object_t entry;
    while((entry=IOIteratorNext(iterator))){
        detected=true;
        IOObjectRelease(entry);
    }
    LOUSBWatcher *watcher=(__bridge LOUSBWatcher *)ctx;
    if(detected && watcher.handler) watcher.handler();
}
@implementation LOUSBWatcher {
    IONotificationPortRef _port;
    io_iterator_t _added,_removed;
}
- (instancetype)initWithHandler:(void (^)(void))handler {
    if((self=[super init])){
        _port=IONotificationPortCreate(kIOMainPortDefault);
        if(!_port) return nil;
        IONotificationPortSetDispatchQueue(_port,dispatch_get_main_queue());
        for(int i=0;i<2;i++) {
            NSMutableDictionary *dict=CFBridgingRelease(IOServiceMatching("IOUSBHostDevice"));
            if(!dict) return nil;
            dict[@"idVendor"]=@0x046d;
            io_iterator_t *iterator=i?&_removed:&_added;
            if(IOServiceAddMatchingNotification(_port,i?kIOTerminatedNotification:kIOFirstMatchNotification,
                (__bridge_retained CFDictionaryRef)dict,usbEvent,(__bridge void *)self,iterator)) return nil;
            usbEvent((__bridge void *)self,*iterator);
        }
        self.handler=handler;
    }
    return self;
}
- (void)dealloc {
    if(_port) IONotificationPortDestroy(_port);
    if(_removed) IOObjectRelease(_removed);
    if(_added) IOObjectRelease(_added);
}
@end
