#import <Foundation/Foundation.h>
#import "HIDPP.h"

@interface LOUSB : NSObject {
@public
    LOReceiver info;
}
@property(nonatomic) int result;
@property(nonatomic) uint32_t location;
@property(nonatomic,readonly) NSString *key;
@property(nonatomic,readonly) NSString *family;
+ (NSArray<LOUSB *> *)scan:(int *)status;
- (int)access:(int (^)(LOWire *wire))block;
@end

// 只接收 USB 设备接入/移除通知，不监控按键或指针。
@interface LOUSBWatcher : NSObject
- (instancetype)initWithHandler:(void (^)(void))handler;
@end
