#import "MacHID.h"
#include <stdio.h>

int main(void){
    @autoreleasepool {
        if(!lo_supported(0xC547) || !lo_unifying(0xC52B) || lo_supported(0xC548)) return 1;
        LOUSBWatcher *watch=[[LOUSBWatcher alloc] initWithHandler:^{}];
        if(!watch){fprintf(stderr,"USB notification registration failed\n");return 1;}
        int status=0;
        NSArray<LOUSB *> *receivers=[LOUSB scan:&status];
        printf("IOKit scan: %lu receiver(s), status=%d. USB watcher: %s\n",
            (unsigned long)receivers.count,status,watch?"registered":"unavailable");
        for(LOUSB *receiver in receivers){
            if(receiver.result) return 1;
            printf("Receiver %04X: %d/%d paired\n",receiver->info.pid,receiver->info.paired,receiver->info.capacity);
        }
        return status?1:0;
    }
}
