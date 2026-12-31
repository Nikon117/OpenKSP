// SPDX-License-Identifier: GPL-3.0-or-later
#include "player.h"
#include <limits.h>
extern mono_bool mono_type_is_primitive(T);

// Reference slots include inherited fields. For an embedded struct the
// boxed MonoObject header is omitted, including for nested value types.
static bool references(K k,size_t *bits,size_t slots,ptrdiff_t base,unsigned depth){
    if(depth>64)__android_log_assert("field recursion","OpenKSP.Mono","Cycle in %s",mono_class_get_name(k));
    bool found=false;
    for(;k;k=mono_class_get_parent(k)){
        if(mono_class_is_enum(k))continue;
        void *iter=NULL;
        F field;
        while((field=mono_class_get_fields(k,&iter))){
            if(mono_field_get_flags(field)&(MONO_FIELD_ATTR_STATIC|MONO_FIELD_ATTR_HAS_RVA))continue;
            T t=mono_field_get_type(field);
            ptrdiff_t offset=base+mono_field_get_offset(field);
            if(mono_type_is_reference(t)){
                if(bits){
                    size_t index=(size_t)offset/sizeof(void*);
                    if(index>=slots || offset%(ptrdiff_t)sizeof(void*))
                        __android_log_assert("offset","OpenKSP.Mono","Bad reference in %s.%s",
                            mono_class_get_name(k),mono_field_get_name(field));
                    unsigned width=sizeof(size_t)*CHAR_BIT;
                    bits[index/width]|=(size_t)1<<(index%width);
                }
                found=true;
            } else if(mono_type_is_struct(t) && !mono_type_is_primitive(t)){
                K child=mono_class_from_mono_type(t);
                if(child && child!=k && references(child,bits,slots,offset-(ptrdiff_t)sizeof(MonoObject),depth+1))
                    found=true;
            }
            if(!bits && found)return true;
        }
    }
    return found;
}
size_t API(class_get_bitmap_size)(K k){
    size_t slots=(size_t)mono_class_instance_size(k)/sizeof(void*);
    return sizeof(size_t)*(1+slots/sizeof(size_t));
}
void API(class_get_bitmap)(K k,size_t *bits){
    memset(bits,0,API(class_get_bitmap_size)(k));
    references(k,bits,mono_class_instance_size(k)/sizeof(void*),0,0);
}
bool API(class_has_references)(K k){
    if(mono_class_get_rank(k)){
        K child=mono_class_get_element_class(k);
        return !mono_class_is_valuetype(child)||references(child,NULL,0,0,0);
    }
    return references(k,NULL,0,0,0);
}

extern char *monoeg_g_utf16_to_utf8(const uint16_t*,long,long*,long*,void*);
extern void mono_unity_g_free(void *);
extern int il2cpp_init(const char *);
extern void il2cpp_set_config(const char *);
extern void il2cpp_set_commandline_arguments(int,const char **,const char *);
static char *utf8(const uint16_t *s){return s?monoeg_g_utf16_to_utf8(s,-1,NULL,NULL,NULL):NULL;}
int API(init_utf16)(const uint16_t *name){
    char *domain=utf8(name);
    int rc=il2cpp_init(domain?domain:"OpenKSP");
    mono_unity_g_free(domain);
    return rc;
}
void API(set_config_utf16)(const uint16_t *file){
    char *name=utf8(file);
    il2cpp_set_config(name);
    mono_unity_g_free(name);
}
void API(set_commandline_arguments_utf16)(int argc,const uint16_t **args,const char *basedir){
    char **temp=calloc(argc+1,sizeof(char*));
    for(int i=0;i<argc;i++)temp[i]=utf8(args[i]);
    il2cpp_set_commandline_arguments(argc,(const char**)temp,basedir);
    for(int i=0;i<argc;i++)mono_unity_g_free(temp[i]);
    free(temp);
}
