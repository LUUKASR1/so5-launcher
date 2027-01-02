// SPDX-License-Identifier: GPL-2.0-or-later
/* sceSaveDataDialog*: reads the game's request and shows it (gpu/shim/bbport_save_dialog.cpp).
 * Button results follow shadPS4's dialog (GPL-2.0-or-later); this game's SDK is older than 4.50,
 * where "No" and the OK of a notice both report a cancel. */
#include "runtime.h"
#include "gpu/bbgpu.h"
#include <stdio.h>
#include <string.h>
#include <time.h>
#define NOT_INITIALIZED ((int32_t)0x80B80003)
#define ALREADY_INITIALIZED ((int32_t)0x80B80004)
#define NOT_FINISHED ((int32_t)0x80B80005)
#define INVALID_STATE ((int32_t)0x80B80006)
#define NOT_RUNNING ((int32_t)0x80B8000B)
#define ARG_NULL ((int32_t)0x80B8000D)

typedef struct { char data[32]; } DirName;
typedef struct { const char *title; const void *icon; uint64_t icon_size; uint8_t reserved[32]; } NewItem;
typedef struct { int32_t user, pad; const char *title_id; const DirName *dirs; uint32_t dir_count, pad2; const NewItem *new_item;
                 uint32_t focus, pad3; const DirName *focus_dir; uint32_t style; uint8_t reserved[32]; } Items;
typedef struct { uint32_t buttons, type; const char *text; uint8_t reserved[32]; } UserMessage;
typedef struct { uint32_t type, pad; uint64_t value; uint8_t reserved[32]; } SystemMessage;
typedef struct { uint32_t type, pad; const char *text; uint32_t system_type; uint8_t reserved[28]; } ProgressBar;
typedef struct { uint8_t base[48]; int32_t size; uint32_t mode, type, pad; const void *animation; const Items *items;
                 const UserMessage *user; const SystemMessage *system; const uint32_t *error; const ProgressBar *progress;
                 void *user_data; const uint32_t *back_option; uint8_t reserved[24]; } DialogParam;
typedef struct { uint32_t mode, result, button, pad; DirName *dir; void *param; void *user_data; uint8_t reserved[32]; } DialogResult;
_Static_assert(sizeof(DialogParam)==152 && sizeof(DialogResult)==72,"OrbisSaveDataDialog layouts");

static int status; /* 0 none, 1 initialized, 2 running, 3 finished */
static uint32_t open_mode;
static int32_t open_user;
static char open_title[16];
static void *open_user_data;

#define MAX_ITEMS 128
static BbSaveDialogItem list[MAX_ITEMS];

static const char *system_text(uint32_t type, uint32_t kind) {
    static const char *const ask[]={"Salvar o jogo?","Carregar este jogo salvo?","Apagar este jogo salvo?"};
    static const char *const busy[]={"Salvando...","Carregando...","Apagando..."};
    static const char *const done[]={"Jogo salvo.","Jogo carregado.","Jogo salvo apagado."};
    const unsigned k=kind>=1 && kind<=3 ? kind-1 : 0;
    switch (type) {
    case 1: return "Nenhum jogo salvo.";
    case 2: return ask[k];
    case 3: return "Gravar por cima deste jogo salvo?";
    case 4: case 8: return "Não há espaço suficiente para salvar.";
    case 5: return busy[k];
    case 6: return "O jogo salvo está danificado.";
    case 7: return done[k];
    case 10: return "O jogo salvo está danificado e será apagado.";
    case 11: return "O jogo salvo está danificado. Ele será apagado e um novo será criado.";
    case 13: return "O jogo salvo está danificado. A cópia de segurança será recuperada.";
    case 14: return "Não é possível criar mais jogos salvos.";
    default: return "";
    }
}

static ABI int32_t dialog_init(void) {
    if (status) return ALREADY_INITIALIZED;
    status=1; return 0;
}
static ABI int32_t dialog_open(const DialogParam *p) {
    if (status!=1 && status!=3) return INVALID_STATE;
    if (!p || !p->items) return ARG_NULL;
    const Items *items=p->items;
    int count=0, focus=0;
    int64_t newest=0, oldest=0; int newest_at=0, oldest_at=0;
    open_mode=p->mode; open_user=items->user; open_user_data=p->user_data;
    snprintf(open_title,sizeof(open_title),"%.10s",items->title_id ? items->title_id : "");
    if (p->type==1 && items->new_item) {
        BbSaveDialogItem *n=&list[count++];
        memset(n,0,sizeof(*n));
        snprintf(n->title,sizeof(n->title),"%s",items->new_item->title ? items->new_item->title : "Novo jogo salvo");
        if (runtime_file_host_path("/app0/sce_sys/save_data.png",n->icon,sizeof(n->icon))) n->icon[0]=0;
    }
    const int first=count;
    for (uint32_t i=0;items->dirs && i<items->dir_count && count<MAX_ITEMS;++i) {
        BbSaveDialogItem *n=&list[count];
        int64_t mtime=0;
        memset(n,0,sizeof(*n));
        snprintf(n->dir,sizeof(n->dir),"%.31s",items->dirs[i].data);
        if (!n->dir[0] || runtime_savedata_describe(open_user,open_title,n->dir,n,&mtime,NULL)) continue;
        time_t t=(time_t)mtime; struct tm *when=localtime(&t);
        if (when) strftime(n->date,sizeof(n->date),"%Y-%m-%d %H:%M",when);
        if (count==first || mtime>newest) { newest=mtime; newest_at=count; }
        if (count==first || mtime<oldest) { oldest=mtime; oldest_at=count; }
        if (items->focus==6 && items->focus_dir && !strncmp(items->focus_dir->data,n->dir,32)) focus=count;
        ++count;
    }
    switch (items->focus) {
    case 1: case 3: focus=count-1; break;
    case 2: focus=first; break;
    case 4: focus=newest_at; break;
    case 5: focus=oldest_at; break;
    default: break;
    }
    BbSaveDialogText text={0};
    const int back=!p->back_option || *p->back_option==0;
    text.mode=p->mode; text.type=p->type; text.back=back;
    text.no_cancels=bbgpu_sdk_version()<0x04500000u;
    if (p->mode==2 && p->user) {
        static const int map[]={BB_SAVE_BUTTONS_OK,BB_SAVE_BUTTONS_YESNO,BB_SAVE_BUTTONS_NONE,BB_SAVE_BUTTONS_OKCANCEL};
        text.buttons=map[p->user->buttons&3];
        text.no_cancels=0;
        snprintf(text.message,sizeof(text.message),"%s",p->user->text ? p->user->text : "");
    } else if (p->mode==3 && p->system) {
        const uint32_t type=p->system->type;
        snprintf(text.message,sizeof(text.message),"%s",system_text(type,p->type));
        text.buttons=type==2 || type==3 ? BB_SAVE_BUTTONS_YESNO
                    : type==5 ? (p->back_option && back ? BB_SAVE_BUTTONS_CANCEL : BB_SAVE_BUTTONS_NONE)
                    : (type==10 || type==11 || type==13) && back ? BB_SAVE_BUTTONS_OKCANCEL : BB_SAVE_BUTTONS_OK;
        text.ok_cancels=text.no_cancels && (type==1 || type==4 || type==6 || type==7 || type==8);
    } else if (p->mode==4) {
        snprintf(text.message,sizeof(text.message),"Save data error 0x%08X.",p->error ? *p->error : 0);
        text.buttons=BB_SAVE_BUTTONS_OK;
    } else if (p->mode==5) {
        const ProgressBar *bar=p->progress;
        snprintf(text.message,sizeof(text.message),"%s",bar && bar->text ? bar->text
                 : bar && bar->system_type==2 ? "Restoring saved data..." : system_text(5,p->type));
        text.buttons=BB_SAVE_BUTTONS_NONE;
    }
    printf("Runtime: save dialog: mode %u, type %u, system message %u, %d saves, focus %d, back %d\n",p->mode,p->type,
           p->mode==3 && p->system ? p->system->type : 0,count,focus,back);
    bbgpu_save_dialog_open(&text,list,count,focus);
    status=2; return 0;
}
static int result_code, result_button; static char result_dir[32];
static ABI int32_t dialog_status(void) {
    if (status==2 && bbgpu_save_dialog_result(&result_code,&result_button,result_dir)) {
        status=3;
        printf("Runtime: save dialog closed: result %d, button %d, '%s'\n",result_code,result_button,result_dir);
    }
    return status;
}
static ABI int32_t dialog_close(const void *p) {
    (void)p;
    if (dialog_status()!=2) return NOT_RUNNING;
    bbgpu_save_dialog_close(); return 0;
}
static ABI int32_t dialog_term(void) {
    if (!status) return NOT_INITIALIZED;
    if (dialog_status()==2) bbgpu_save_dialog_close();
    status=0; return 0;
}
static ABI int32_t dialog_result(DialogResult *r) {
    if (dialog_status()!=3) return NOT_FINISHED;
    if (!r) return ARG_NULL;
    r->mode=open_mode; r->result=(uint32_t)result_code; r->button=(uint32_t)result_button; r->user_data=open_user_data;
    if (r->dir) { memset(r->dir,0,sizeof(*r->dir)); snprintf(r->dir->data,sizeof(r->dir->data),"%s",result_dir); }
    if (r->param && result_dir[0]) {
        static BbSaveDialogItem unused; int64_t mtime;
        runtime_savedata_describe(open_user,open_title,result_dir,&unused,&mtime,r->param);
    }
    return 0;
}
static ABI int32_t dialog_ready(void) { return 1; }
static ABI int32_t dialog_progress(int32_t target, uint32_t rate) {
    (void)target;
    if (dialog_status()!=2) return NOT_RUNNING;
    bbgpu_save_dialog_progress((int)rate); return 0;
}
static const RuntimeExport exports[]={
    {"sceSaveDataDialogInitialize",dialog_init}, {"sceSaveDataDialogOpen",dialog_open},
    {"sceSaveDataDialogUpdateStatus",dialog_status}, {"sceSaveDataDialogGetStatus",dialog_status},
    {"sceSaveDataDialogClose",dialog_close}, {"sceSaveDataDialogTerminate",dialog_term},
    {"sceSaveDataDialogGetResult",dialog_result}, {"sceSaveDataDialogIsReadyToDisplay",dialog_ready},
    {"sceSaveDataDialogProgressBarSetValue",dialog_progress},
};
uintptr_t runtime_so5_dialog_resolve(const char *name) { return RUNTIME_LOOKUP(exports,name); }
