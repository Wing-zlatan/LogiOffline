#pragma once
#include <stdbool.h>
#include <stdint.h>

enum {
    LO_IO=-1, LO_TIMEOUT=-2, LO_CHANGED=-3, LO_INVALID=-4, LO_CHECK=-5,
    LO_FULL=-6, LO_CANCEL=-7, LO_NO_NEW=-8, LO_UNSUPPORTED=-9, LO_BUSY=-10,
    LO_DENIED=-11, LO_BACKUP=-12, LO_PAIR_CLOSE=-13, LO_WRITTEN=-14,
    LO_STAGES=5, LO_PROFILES=5, LO_SLOTS=6, LO_LEVELS=1024
};

// send 接收完整 HID 报告；recv 只返回 7/20 字节的管理报告，0 表示超时。
typedef struct {
    void *context;
    int (*send)(void *,const uint8_t *,int);
    int (*recv)(void *,uint8_t *,int);
    unsigned sequence;
    int pairingEvent;
} LOWire;

typedef struct {
    int number, sector, defaultIndex, dpi[LO_STAGES];
    uint8_t raw[256];
} LOProfile;

typedef struct {
    int feature, mode, active, size, count, chosen;
    uint8_t descriptor[16], directory[256];
    LOProfile profiles[LO_PROFILES];
} LOBoard;

typedef struct {
    int slot, kind, model, battery, sensor, current, levelCount, boardError;
    bool online, charging;
    uint32_t serial;
    char name[100];
    int levels[LO_LEVELS];
    LOBoard board;
} LODevice;

typedef struct {
    uint32_t serial;
    int pid, capacity, paired, remaining;
    LODevice devices[LO_SLOTS];
} LOReceiver;

typedef bool (*LOBackup)(void *,const uint8_t *,int);
typedef bool (*LOProgress)(void *,int);
bool lo_supported(int pid);
bool lo_unifying(int pid);
int lo_read(LOWire *w,int pid,LOReceiver *r);
int lo_index(const LODevice *d,int dpi);
int lo_step(const LODevice *d,int value,int direction);
int lo_decode(const LODevice *d,const uint8_t *data,int length,LOProfile *p);
int lo_encode(const LODevice *d,const LOProfile *p,const int *values,int selected,uint8_t *bytes);
int lo_temporary(LOWire *w,const LOReceiver *r,int index,int stage,int dpi);
int lo_save(LOWire *w,const LOReceiver *r,int index,int profile,const int *values,int selected,LOBackup backup,void *context);
int lo_pair(LOWire *w,const LOReceiver *r,LOProgress progress,void *context);
int lo_remove(LOWire *w,const LOReceiver *r,int index);
