// SPDX-License-Identifier: GPL-3.0-or-later
#include "player.h"
#include <dirent.h>
#include <limits.h>
#include <pthread.h>
#include <strings.h>
#include <unistd.h>

extern void mono_unity_set_data_dir(const char*);
extern void mono_unity_install_unitytls_interface(void*);
extern void mono_set_find_plugin_callback(const char *(*)(const char *));
extern void mono_unity_runtime_set_main_args(int, const char **);
extern char *mono_get_runtime_build_info(void);
extern void *mono_unity_alloc(size_t);
extern void mono_unity_g_free(void *);
extern void openksp_register_calls(void);
extern void openksp_debug_init(void);
MonoDomain *player_domain;
static char managed[PATH_MAX],data[PATH_MAX];
static int argc_saved;
static const char **argv_saved;
static void (*logger)(const char *);
const char *player_managed_dir(void) { return managed; }

static void log_record(const char *domain,const char *level,const char *message,mono_bool fatal,void *user) {
    __android_log_print(fatal?ANDROID_LOG_FATAL:ANDROID_LOG_INFO,"OpenKSP.Mono","%s %s %s",
                        domain?domain:"Mono",level?level:"",message?message:"");
}
static void print_record(const char *msg,mono_bool out) {
    if(logger) logger(msg);
    else INFO("%s",msg);
}
void API(register_log_callback)(void (*cb)(const char *)) {logger=cb;}
void API(set_find_plugin_callback)(const char *(*find)(const char *)){mono_set_find_plugin_callback(find);}
void API(unity_install_unitytls_interface)(void *api){mono_unity_install_unitytls_interface(api);}
void API(set_commandline_arguments)(int count,const char **args,const char *dir){
    if(count<=0 || !args)return;
    for(int i=0;i<argc_saved;i++)free((void*)argv_saved[i]);
    free(argv_saved);
    argc_saved=count;
    argv_saved=calloc((size_t)count+1,sizeof(char*));
    for(int i=0;i<count;++i) argv_saved[i]=strdup(args[i]);
    if(player_domain)mono_unity_runtime_set_main_args(argc_saved,argv_saved);
}
void API(set_data_dir)(const char *path){INFO("Player data %s",path);}
void API(set_temp_dir)(const char *path){if(path && *path)setenv("TMPDIR",path,1);}
void API(set_config_dir)(const char *path){INFO("Player config %s",path);}
void API(set_config)(const char *path){INFO("Player executable %s",path);}
void API(set_memory_callbacks)(void *callbacks){
    // IL2CPP and Mono have different allocator callback structures.
    INFO("Mono uses its own allocator; IL2CPP allocator supplied=%d",callbacks!=NULL);
}
void *API(alloc)(size_t n){return mono_unity_alloc(n);}
void API(free)(void *p){mono_unity_g_free(p);}
I API(get_corlib)(void){return mono_get_corlib();}
MonoDomain *API(domain_get)(void){return player_domain;}
void API(shutdown)(void){
    INFO("Shutdown");
    if (player_domain) mono_jit_cleanup(player_domain);
    player_domain=NULL;
}
static const char *assembly_leaf(const char *path){
    const char *leaf=path;
    if(path)for(const char *p=path;*p;p++)if(*p=='/'||*p=='\\')leaf=p+1;
    return leaf;
}

struct lookup {const char *leaf;size_t length;bool extension;unsigned rank;A match;};

// Unity searches the full list for a simple assembly name before trying
// image filenames. With no extension it repeats the lookup for .dll then .exe.
static void consider(struct lookup *q,A assembly,const char *candidate,bool image){
    if(!candidate||strncasecmp(q->leaf,candidate,q->length))return;
    const char *suffix=candidate+q->length;
    unsigned rank;
    if(!*suffix && (!image||q->extension))rank=image?1:0;
    else if(!q->extension && !strcasecmp(suffix,".dll"))rank=image?2:1;
    else if(!q->extension && !strcasecmp(suffix,".exe"))rank=image?4:3;
    else return;
    if(rank<q->rank){q->rank=rank;q->match=assembly;}
}
static void match_assembly(A assembly,void *ctx){
    // Mono holds the domain assembly lock here. These getters only read
    // existing metadata. Never load, invoke or publish a TLS snapshot here.
    struct lookup *q=ctx;
    if(!q->rank)return;
    MonoAssemblyName *id=mono_assembly_get_name(assembly);
    if(id)consider(q,assembly,mono_assembly_name_get_name(id),false);
    I image=mono_assembly_get_image(assembly);
    if(image)consider(q,assembly,assembly_leaf(mono_image_get_filename(image)),true);
}
A API(domain_assembly_open)(MonoDomain *d,const char *name){
    if(!d)d=player_domain;
    const char *leaf=assembly_leaf(name);
    if(!d||!leaf||!*leaf)return NULL;
    const char *dot=strrchr(leaf,'.');
    bool extension=dot&&(!strcasecmp(dot,".dll")||!strcasecmp(dot,".exe"));
    struct lookup q={leaf,strlen(leaf),extension,UINT_MAX,NULL};
    mono_domain_assembly_foreach(d,match_assembly,&q);
    // The domain owns this assembly, including plugins loaded from GameData.
    if(q.match)return q.match;
    if(!*managed)return NULL;
    char path[PATH_MAX];
    int n=snprintf(path,sizeof path,"%s/%s%s",managed,leaf,extension?"":".dll");
    if(n<0||n>=PATH_MAX)return NULL;
    A value=mono_domain_assembly_open(d,path);
    if(!value) ERROR("Open failed: %s",path);
    return value;
}
struct loaded {size_t count,capacity; A *entries; bool failed;};
static void record(A assembly,void *ctx){
    struct loaded *l=ctx;
    if(l->failed)return;
    if(l->count+1>=l->capacity){
        size_t capacity=l->capacity?2*l->capacity:128;
        A *p=realloc(l->entries,capacity*sizeof(A));
        if(!p){l->failed=true;return;}
        l->capacity=capacity;
        l->entries=p;
    }
    l->entries[l->count++]=assembly;
    l->entries[l->count]=NULL;
}
static pthread_key_t snapshot;
static pthread_once_t init_snapshot=PTHREAD_ONCE_INIT;
static int key_error;
static void init_key(void){key_error=pthread_key_create(&snapshot,free);}
A *API(domain_get_assemblies)(MonoDomain *d,size_t *count){
    if(!count)return NULL;
    *count=0;
    if(!d)d=player_domain;
    if(!d)return NULL;
    pthread_once(&init_snapshot,init_key);
    if(key_error){ERROR("No assembly snapshot key");return NULL;}
    struct loaded loaded={0};
    mono_domain_assembly_foreach(d,record,&loaded);
    void *old=pthread_getspecific(snapshot);
    if(loaded.failed||pthread_setspecific(snapshot,loaded.entries)){
        ERROR("Could not snapshot assemblies");
        free(loaded.entries);
        return NULL;
    }
    free(old);
    *count=loaded.count;
    return loaded.entries;
}

static int include_dll(const struct dirent *item) {
    const char *s=strrchr(item->d_name,'.');
    return s && strcasecmp(s,".dll")==0;
}
int API(init)(const char *domain){
    if(player_domain)return 1;
    const char *root=getenv("OPENKSP_GAME");
    const char *cache=getenv("OPENKSP_CACHE");
    if(!root||!cache || snprintf(data,sizeof data,"%s/KSP_Data",root)>=PATH_MAX ||
        snprintf(managed,sizeof managed,"%s/Managed",data)>=PATH_MAX){
        ERROR("Expected OPENKSP_GAME and OPENKSP_CACHE"); return 0;
    }
    INFO("Init %s from %s",domain,managed);
    setenv("HOME",cache,1);
    setenv("TMPDIR",cache,1);
    mono_trace_set_log_handler(log_record,NULL);
    mono_trace_set_print_handler(print_record);
    mono_trace_set_printerr_handler(print_record);
    mono_set_dirs(managed,cache);
    mono_set_assemblies_path(managed);
    mono_unity_set_data_dir(data);
    mono_config_parse(NULL);
    openksp_debug_init();
    player_domain=mono_jit_init_version(domain,"v4.0.30319");
    if(!player_domain){ERROR("Mono initialization failed");return 0;}
    mono_thread_set_main(mono_thread_current());
    openksp_register_calls();
    mono_domain_set_config(player_domain,managed,"OpenKSP.config");
    // Android starts the Activity through Zygote. The player can supply an
    // empty argument list. KSP and its plugins expect argv[0] to be present.
    if(!argc_saved){
        const char *argv0=getprogname();
        if(!argv0||!*argv0)argv0=managed;
        API(set_commandline_arguments)(1,&argv0,root);
    }else mono_unity_runtime_set_main_args(argc_saved,argv_saved);
    INFO("Managed command line count=%d executable=%s",argc_saved,argv_saved[0]);
    char *build=mono_get_runtime_build_info();
    INFO("Runtime %s",build);
    mono_free(build);
    struct dirent **files=NULL;
    int count=scandir(managed,&files,include_dll,alphasort), errors=0;
    for(int i=0;i<count;i++){
        if(!API(domain_assembly_open)(player_domain,files[i]->d_name))++errors;
        free(files[i]);
    }
    free(files);
    INFO("Managed %d assemblies, %d failures",count,errors);
    return count>0 && !errors;
}
