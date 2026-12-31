// SPDX-License-Identifier: GPL-3.0-or-later
#define _GNU_SOURCE
#include "player.h"
#include <mono/metadata/blob.h>
#include <sched.h>
#include <pthread.h>
#include <stdatomic.h>
#include <limits.h>

#define HEADER_FN(n) extern uint32_t mono_unity_##n(void); FN0(uint32_t,n,mono_unity_##n)
HEADER_FN(allocation_granularity)
HEADER_FN(object_header_size)
HEADER_FN(array_object_header_size)
HEADER_FN(offset_of_array_length_in_array_object_header)
HEADER_FN(offset_of_array_bounds_in_array_object_header)

SAME2(K,array_class_get,K,uint32_t)
SAME3(K,bounded_array_class_get,K,uint32_t,bool)
SAME1(int,array_element_size,K)
SAME1(uint32_t,array_length,MonoArray*)
uint32_t API(array_get_byte_length)(MonoArray *a){
    return mono_array_length(a)*mono_array_element_size(mono_object_get_class((O)a));
}
MonoArray *API(array_new)(K k,uintptr_t length){return mono_array_new(D,k,length);}
MonoArray *API(array_new_specific)(K k,uintptr_t length){
    MonoVTable *v=k?mono_class_vtable(D,k):NULL;
    if(!v){ERROR("Missing array vtable");return NULL;}
    return mono_array_new_specific(v,length);
}
MonoArray *API(array_new_full)(K k,uintptr_t *len,intptr_t *bounds){return mono_array_new_full(D,k,len,bounds);}

SAME1(int32_t,string_length,S)
SAME1(mono_unichar2*,string_chars,S)
S API(string_new)(const char *p){return mono_string_new(D,p);}
S API(string_new_len)(const char *p,uint32_t n){return mono_string_new_len(D,p,n);}
S API(string_new_utf16)(const mono_unichar2 *p,int32_t n){return mono_string_new_utf16(D,p,n);}
SAME1(S,string_new_wrapper,const char*)
SAME1(S,string_intern,S)
SAME1(S,string_is_interned,S)
SAME1(K,object_get_class,O)
SAME1(uint32_t,object_get_size,O)
SAME2(M,object_get_virtual_method,O,M)
O API(object_new)(K k){return mono_object_new(D,k);}
SAME1(void*,object_unbox,O)
O API(value_box)(K k,void *data){return mono_value_box(D,k,data);}
static void describe(O ex,char *buf,int size,bool stack);
static void report_exception(O error,K klass,const char *method,O *exc){
    const char *name=klass?mono_class_get_name(klass):"<unknown>";
    const char *kind=mono_class_get_name(mono_object_get_class(error));
    if(exc){
        *exc=error;
        ERROR("exception %s invoking %s.%s",kind,name,method);
    }else{
        // Unity did not request an exception object. Keep the original
        // message and inner exception in logcat without unwinding into C.
        static _Thread_local bool reporting;
        if(reporting){ERROR("exception %s invoking %s.%s",kind,name,method);return;}
        reporting=true;
        char text[3072];
        describe(error,text,sizeof text,false);
        ERROR("exception %s invoking %s.%s: %s",kind,name,method,text);
        reporting=false;
    }
}
static O reject(M method,O *exc,const char *kind,const char *reason){
    const char *name=method?mono_method_get_name(method):"<null>";
    const char *klass=method?mono_class_get_name(mono_method_get_class(method)):"<unknown>";
    ERROR("%s invoking %s.%s: %s",kind,klass,name,reason);
    if(exc)*exc=(O)mono_exception_from_name_msg(mono_get_corlib(),"System",kind,reason);
    return NULL;
}

// mono_runtime_class_init asserts on a thrown .cctor in Unity's 2019 fork.
// Use the public RuntimeTypeHandle overload, which propagates MonoError as
// a managed exception. Only the corlib method is cached. Mono owns the
// per-domain initialization state, including recursion and failed classes.
static M run_class_constructor;
static pthread_once_t find_constructor=PTHREAD_ONCE_INIT;
static void find_class_constructor(void){
    K helpers=mono_class_from_name(mono_get_corlib(),"System.Runtime.CompilerServices","RuntimeHelpers");
    K handle=mono_class_from_name(mono_get_corlib(),"System","RuntimeTypeHandle");
    if(!helpers||!handle||mono_class_value_size(handle,NULL)!=sizeof(T))return;
    void *iter=NULL;
    M m;
    while((m=mono_class_get_methods(helpers,&iter))){
        if(strcmp(mono_method_get_name(m),"RunClassConstructor"))continue;
        unsigned flags=mono_method_get_flags(m,NULL);
        if(!(flags&MONO_METHOD_ATTR_STATIC)||(flags&MONO_METHOD_ATTR_ACCESS_MASK)!=MONO_METHOD_ATTR_PUBLIC)continue;
        MonoMethodSignature *sig=openksp_signature(m);
        void *param=NULL;
        if(sig&&mono_signature_get_param_count(sig)==1 &&
           mono_class_from_mono_type(mono_signature_get_params(sig,&param))==handle){
            run_class_constructor=m;
            return;
        }
    }
}
bool openksp_init_class(K k){
    if(!k||!D){ERROR("Missing class or domain for type initialization");return false;}
    pthread_once(&find_constructor,find_class_constructor);
    if(!run_class_constructor){ERROR("RuntimeHelpers.RunClassConstructor(RuntimeTypeHandle) unavailable");return false;}
    // A Unity 2019 RuntimeTypeHandle contains the MonoType* returned here.
    T type=mono_class_get_type(k);
    void *args[]={&type};
    O error=NULL;
    mono_runtime_invoke(run_class_constructor,NULL,args,&error);
    if(error){report_exception(error,k,".cctor",NULL);return false;}
    return true;
}
void API(runtime_class_init)(K k){openksp_init_class(k);}
static O invoke(M method,void *obj,void **args,O *exc){
    O error=NULL;
    O result=mono_runtime_invoke(method,obj,args,&error);
    if(error){
        report_exception(error,mono_method_get_class(method),mono_method_get_name(method),exc);
        return NULL;
    }
    if(exc)*exc=NULL;
    return result;
}
extern M il2cpp_class_get_method_from_name(K,const char*,int);
void API(runtime_object_init_exception)(O obj,O *exc){
    if(!obj){reject(NULL,exc,"ArgumentNullException","Missing constructor target");return;}
    K klass=mono_object_get_class(obj);
    M ctor=il2cpp_class_get_method_from_name(klass,".ctor",0);
    if(ctor){
        void *target=mono_class_is_valuetype(mono_method_get_class(ctor))?mono_object_unbox(obj):obj;
        invoke(ctor,target,NULL,exc);
    }else{
        char name[512];
        snprintf(name,sizeof name,"%s.%s..ctor()",mono_class_get_namespace(klass),mono_class_get_name(klass));
        reject(NULL,exc,"MissingMethodException",name);
    }
}
void API(runtime_object_init)(O obj){API(runtime_object_init_exception)(obj,NULL);}
static atomic_uint calls;
static bool allow_null_slot(T type){
    if(!type)return false;
    int kind=mono_type_get_type(type);
    if(!mono_type_is_byref(type)&&(mono_type_is_reference(type)||kind==MONO_TYPE_PTR))return true;
    // Mono passes Nullable<T> (including byref) as a boxed T or NULL.
    if(kind!=MONO_TYPE_GENERICINST)return false;
    K k=mono_class_from_mono_type(type);
    return k&&mono_class_get_image(k)==mono_get_corlib()&&
           !strcmp(mono_class_get_name(k),"Nullable`1")&&!strcmp(mono_class_get_namespace(k),"System");
}
O API(runtime_invoke)(M method,void *obj,void **args,O *exc){
    MonoMethodSignature *sig=openksp_signature(method);
    if(!sig)return reject(method,exc,"MissingMethodException","Missing method or signature");
    if(!obj&&mono_signature_is_instance(sig))
        return reject(method,exc,"ArgumentNullException","Missing instance target");
    unsigned count=mono_signature_get_param_count(sig);
    if(!args&&count)
        return reject(method,exc,"ArgumentNullException","Missing raw arguments");
    // The raw ABI has no caller-supplied count or boxed type tags. Check
    // missing value storage, inspecting parameter types only for NULL slots.
    void *iter=NULL;
    unsigned next=0;
    for(unsigned i=0;i<count;i++)if(!args[i]){
        T type=NULL;
        while(next<=i){type=mono_signature_get_params(sig,&iter);next++;}
        if(!allow_null_slot(type))
            return reject(method,exc,"ArgumentNullException","Missing raw value or reference storage");
    }
    if(atomic_load_explicit(&calls,memory_order_relaxed)<15 &&
       atomic_fetch_add_explicit(&calls,1,memory_order_relaxed)<15)
        INFO("invoke %s.%s",mono_class_get_name(mono_method_get_class(method)),mono_method_get_name(method));
    return invoke(method,obj,args,exc);
}
static bool compatible(T type,O arg){
    // Mono's array invoker unboxes directly. Unsupported signature kinds or
    // a non-IntPtr pointer argument can abort the process in object.c.
    int kind=mono_type_get_type(type);
    if(kind==MONO_TYPE_PTR)return !arg||mono_object_get_class(arg)==mono_get_intptr_class();
    if(kind==MONO_TYPE_VAR||kind==MONO_TYPE_MVAR||kind==MONO_TYPE_TYPEDBYREF||
       kind==MONO_TYPE_FNPTR||kind==MONO_TYPE_VOID)return false;
    if(!arg)return true; // Includes null out arguments and Nullable<T>.
    K expected=mono_class_from_mono_type(type);
    K actual=mono_object_get_class(arg);
    return expected&&(expected==actual||mono_class_is_assignable_from(expected,actual));
}
O API(runtime_invoke_convert_args)(M method,void *obj,O *args,int count,O *exc){
    MonoMethodSignature *sig=openksp_signature(method);
    if(!sig)return reject(method,exc,"MissingMethodException","Missing method or signature");
    if(count<0||(unsigned)count!=mono_signature_get_param_count(sig))
        return reject(method,exc,"ArgumentException","Incorrect argument count");
    if(count&&!args)return reject(method,exc,"ArgumentNullException","Missing boxed arguments");
    if(!obj&&mono_signature_is_instance(sig)&&strcmp(mono_method_get_name(method),".ctor"))
        return reject(method,exc,"ArgumentNullException","Missing instance target");
    void *iter=NULL;
    for(int i=0;i<count;i++){
        T type=mono_signature_get_params(sig,&iter);
        if(!type||!compatible(type,args[i])){
            char msg[128];
            snprintf(msg,sizeof msg,"Incompatible boxed argument at index %d",i);
            return reject(method,exc,"ArgumentException",msg);
        }
    }
    MonoArray *array=mono_array_new(D,mono_get_object_class(),count);
    for(int j=0;j<count;j++)mono_array_setref(array,j,args[j]);
    O error=NULL;
    O result=mono_runtime_invoke_array(method,obj,array,&error);
    for(int j=0;j<count;j++)args[j]=mono_array_get(array,O,j);
    if(error){
        report_exception(error,mono_method_get_class(method),mono_method_get_name(method),exc);
        return NULL;
    }
    if(exc)*exc=NULL;
    return result;
}
extern void mono_runtime_unhandled_exception_policy_set(int);
SAME1(void,runtime_unhandled_exception_policy_set,int)
SAME1(void,raise_exception,MonoException*)
MonoException *API(exception_from_name_msg)(I image,const char *ns,const char *name,const char *msg){
    return mono_exception_from_name_msg(image,ns,name,msg);
}
SAME1(MonoException*,get_exception_argument_null,const char*)
SAME1(void,unhandled_exception,O)
static void describe(O ex,char *buf,int size,bool stack){
    if(!buf || size<=0)return;
    O error=NULL;
    S s=NULL;
    if(stack){
        M get=mono_class_get_method_from_name(mono_get_exception_class(),"get_StackTrace",0);
        if(get)s=(S)mono_runtime_invoke(get,ex,NULL,&error);
    }else s=mono_object_to_string(ex,&error);
    char *p=s&&!error?mono_string_to_utf8(s):NULL;
    snprintf(buf,size,"%s",p?p:stack?"":mono_class_get_name(mono_object_get_class(ex)));
    if(p)mono_free(p);
}
void API(format_exception)(O ex,char *buf,int size){describe(ex,buf,size,false);}
void API(format_stack_trace)(O ex,char *buf,int size){describe(ex,buf,size,true);}

MonoThread *API(thread_current)(void){return player_domain&&D?mono_thread_current():NULL;}
SAME1(MonoThread*,thread_attach,MonoDomain*)
SAME1(void,thread_detach,MonoThread*)
bool API(is_vm_thread)(MonoThread *thread){return thread&&!mono_thread_is_foreign(thread);}
void API(set_default_thread_affinity)(int64_t mask){
    if(mask>0 && sched_setaffinity(0,sizeof(mask),(cpu_set_t*)&mask)!=0)
        ERROR("Could not set thread affinity %lld",(long long)mask);
}

void API(monitor_enter)(O o){mono_monitor_enter(o);}
SAME2(bool,monitor_try_enter,O,uint32_t)
SAME1(void,monitor_exit,O)
static O monitor(O obj,const char *name,int *timeout){
    K klass=mono_class_from_name(mono_get_corlib(),"System.Threading","Monitor");
    char desc[80];
    snprintf(desc,sizeof desc,":%s(object%s)",name,timeout?",int":"");
    MonoMethodDesc *d=mono_method_desc_new(desc,false);
    M m=mono_method_desc_search_in_class(d,klass);
    mono_method_desc_free(d);
    if(!m)__android_log_assert("Monitor","OpenKSP.Mono","Missing Monitor%s",desc);
    void *argv[]={obj,timeout};
    O exc=NULL;
    O result=mono_runtime_invoke(m,NULL,argv,&exc);
    if(exc)mono_raise_exception((MonoException*)exc);
    return result;
}
void API(monitor_pulse)(O obj){monitor(obj,"Pulse",NULL);}
void API(monitor_pulse_all)(O obj){monitor(obj,"PulseAll",NULL);}
void API(monitor_wait)(O obj){monitor(obj,"Wait",NULL);}
bool API(monitor_try_wait)(O obj,int timeout){return *(uint8_t*)mono_object_unbox(monitor(obj,"Wait",&timeout));}

// Unity registers its own native implementations once. Keep full overload
// names, including argument types where present.
struct entry {char *name; const void *method;};
static struct entry *icalls;
static size_t used,capacity;
extern const void *openksp_bundle_call(const char *, const void *);
void API(add_internal_call)(const char *name,const void *method){
    method=openksp_bundle_call(name,method);
    if(used==capacity){
        capacity=capacity?capacity*2:1024;
        icalls=realloc(icalls,capacity*sizeof(*icalls));
        if(!icalls)abort();
    }
    icalls[used++]=(struct entry){strdup(name),method};
    if(used==1 || !(used%2048))INFO("icall %zu %s",used,name);
    if(player_domain)mono_add_internal_call(icalls[used-1].name,method);
}
void openksp_register_calls(void){
    for(size_t i=0;i<used;i++)mono_add_internal_call(icalls[i].name,icalls[i].method);
}
const void *API(resolve_icall)(const char *name){
    for(size_t i=used;i--;)
        if(!strcmp(name,icalls[i].name))return icalls[i].method;
    ERROR("Missing icall %s",name);
    return NULL;
}
