// SPDX-License-Identifier: GPL-2.0-or-later
/* Functions Star Ocean 5 (CUSA03219) imports and Bloodborne does not. Module information, time
 * zones and exception helpers follow driveclub-recomp's runtime_ss.c (GPL-2.0); the disc map
 * results follow shadPS4 (GPL-2.0-or-later). Services with no counterpart on a PC (recording,
 * broadcasting, the system's music player) answer success and are logged once. */
#include "runtime.h"
#include "runtime_trophy.h"
#include <arpa/inet.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#define KERNEL_ESRCH ((int32_t)0x80020003)
#define ONCE(msg) do { static int once_; if (!__sync_lock_test_and_set(&once_,1)) printf("Runtime: %s\n",msg); } while (0)

static ABI int32_t ok(void) { return 0; }
static ABI int32_t capture_ok(void) { ONCE("screenshot/recording/broadcast settings accepted and ignored"); return 0; }

/* The linked image is one flat module: "not found", the caller uses its own unwind tables. */
static ABI int32_t module_info_not_found(uint64_t address, int32_t flags, void *info) {
    (void)address; (void)flags; (void)info; return KERNEL_ESRCH;
}
typedef struct { uint64_t address; const char *name; const void *phdr; uint16_t count; } PhdrInfo;
typedef struct { uint32_t type, flags; uint64_t offset, vaddr, paddr, filesz, memsz, align; } Phdr64;
static ABI int32_t elf_phdr_match_addr(const PhdrInfo *info, uint64_t address) {
    if (!info || !info->phdr) return 0;
    const Phdr64 *ph=info->phdr;
    for (unsigned i=0;i<info->count;++i) {
        if (ph[i].type!=1 || !(ph[i].flags&1)) continue;
        const uint64_t begin=info->address+ph[i].vaddr;
        if (address>=begin && address-begin<ph[i].memsz) return 1;
    }
    return 0;
}
static ABI int32_t is_signal_return(uint64_t pc) { (void)pc; return 0; }

typedef struct { int64_t t; uint32_t west_sec, dst_sec; } Timesec;
/* Seconds the local clock is ahead of UTC at that moment, daylight saving included. */
static int64_t local_offset(time_t utc, int64_t *dst) {
    struct tm *p=localtime(&utc); /* thread-local storage in the Windows CRT */
    if (!p) { *dst=0; return 0; }
    struct tm local=*p;
    *dst=local.tm_isdst>0 ? 3600 : 0;
    p=gmtime(&utc);
    if (!p) return 0;
    struct tm gmt=*p;
    int days=local.tm_yday-gmt.tm_yday;
    if (local.tm_year!=gmt.tm_year) days=local.tm_year>gmt.tm_year ? 1 : -1;
    return ((days*24ll+local.tm_hour-gmt.tm_hour)*60+local.tm_min-gmt.tm_min)*60;
}
static void fill_timesec(Timesec *st, int64_t t, int64_t offset, int64_t dst) {
    if (st) *st=(Timesec){t,(uint32_t)-(int32_t)(offset-dst),(uint32_t)dst};
}
static ABI int32_t utc_to_local(int64_t utc, int64_t *local, Timesec *st, uint64_t *dst_out) {
    int64_t dst; const int64_t offset=local_offset((time_t)utc,&dst);
    if (local) *local=utc+offset;
    fill_timesec(st,utc,offset,dst);
    if (dst_out) *dst_out=(uint64_t)dst;
    return 0;
}
static ABI int32_t local_to_utc(int64_t local, int64_t unused, int64_t *utc, Timesec *st, int32_t *dst_out) {
    (void)unused;
    int64_t dst, offset=local_offset((time_t)local,&dst);
    offset=local_offset((time_t)(local-offset),&dst);
    if (utc) *utc=local-offset;
    fill_timesec(st,local,offset,dst);
    if (dst_out) *dst_out=(int32_t)dst;
    return 0;
}

/* FreeBSD's scheduling range for SCHED_FIFO/RR as the PS4 reports it. */
static ABI int32_t sched_max(int32_t policy) { (void)policy; return 767; }
static ABI int32_t sched_min(int32_t policy) { (void)policy; return 256; }
static ABI int32_t guest_inet_pton(int32_t family, const char *text, void *out) {
    if (family!=2) return -1; /* AF_INET only; no online play */
    return inet_pton(AF_INET,text,out);
}
/* The game never creates a fiber (sceFiberInitialize is not imported); a library asks whether it
 * runs in one. Run/Switch/ReturnToThread stay unresolved: a call to them must be seen. */
static ABI int32_t fiber_get_self(void **fiber) { (void)fiber; return (int32_t)0x80590005; }

static ABI int32_t disc_map_none(void) { return (int32_t)0x81100004; } /* no bitmap: all on disk */
static ABI int32_t disc_map_range(const char *path, int64_t offset, int64_t bytes, int32_t *flags,
                                  int32_t *a, int32_t *b) {
    (void)path; (void)offset; (void)bytes;
    if (flags) *flags=0;
    if (a) *a=0;
    if (b) *b=0;
    return 0;
}
static ABI const char *ajm_error_text(int32_t code) { (void)code; return "sceAjm error"; }
static ABI int32_t entitlement_key(uint32_t label, const void *entitlement, void *key) {
    (void)label; (void)entitlement; (void)key; return (int32_t)0x80D90007; /* no entitlement */
}

/* Which trophies are unlocked: 128 flag bits, from the events in <user>/trophies.jsonl. */
#define SO5_TROPHIES 41 /* TROP000.PNG to TROP040.PNG in the game's trophy00.trp */
static ABI int32_t trophy_unlock_state(int32_t context, int32_t handle, uint32_t flags[4], uint32_t *count) {
    (void)context; (void)handle;
    if (!flags || !count) return (int32_t)0x80551604; /* INVALID_ARGUMENT */
    memset(flags,0,16);
    *count=SO5_TROPHIES;
    char path[4096], line[256];
    const char *user=runtime_file_user_dir();
    if (!user || snprintf(path,sizeof(path),"%s/" TROPHY_STORE_FILE,user)>=(int)sizeof(path)) return 0;
    FILE *file=fopen(path,"rb");
    if (!file) return 0; /* none unlocked yet */
    while (fgets(line,sizeof(line),file)) {
        const char *id=strstr(line,"\"trophy_id\":");
        if (!id || !strstr(line,trophy_store_title_id())) continue;
        const long n=strtol(id+12,NULL,10);
        if (n>=0 && n<SO5_TROPHIES) flags[n/32]|=1u<<(n%32);
    }
    fclose(file);
    return 0;
}

static const RuntimeExport exports[] = {
    {"sceNpTrophyGetTrophyUnlockState",trophy_unlock_state},
    {"sceNpTrophyDestroyHandle",ok}, {"sceNpTrophyDestroyContext",ok},
    {"sceKernelGetModuleInfoFromAddr",module_info_not_found},
    {"sceKernelGetModuleInfoForUnwind",module_info_not_found},
    {"__elf_phdr_match_addr",elf_phdr_match_addr}, {"_is_signal_return",is_signal_return},
    {"sceKernelConvertUtcToLocaltime",utc_to_local}, {"sceKernelConvertLocaltimeToUtc",local_to_utc},
    {"sched_get_priority_max",sched_max}, {"sched_get_priority_min",sched_min},
    {"inet_pton",guest_inet_pton}, {"sceKernelSetGPO",ok}, {"sceFiberGetSelf",fiber_get_self},
    {"sceDiscMapIsRequestOnHDD",disc_map_none}, {"sceDiscMapRequestToBlockRange",disc_map_range},
    {"sceAjmStrError",ajm_error_text}, {"sceAppContentGetEntitlementKey",entitlement_key},
    {"sceSystemServiceDisableMusicPlayer",ok}, {"sceNpTrophyAbortHandle",ok},
    {"sceScreenShotDisable",capture_ok}, {"sceScreenShotEnable",capture_ok},
    {"sceVideoRecordingSetInfo",capture_ok}, {"sceGameLiveStreamingInitialize",capture_ok},
    {"sceGameLiveStreamingEnableLiveStreaming",capture_ok},
};
uintptr_t runtime_so5_resolve(const char *name) { return RUNTIME_LOOKUP(exports,name); }
