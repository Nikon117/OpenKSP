// SPDX-License-Identifier: GPL-3.0-or-later
#include "player.h"
#include <mono/metadata/tokentype.h>
#include <mono/metadata/blob.h>
extern int mono_class_is_generic(K), mono_class_is_inflated(K), mono_class_is_blittable(K);
extern int mono_unity_class_is_abstract(K), mono_unity_class_is_interface(K);
extern void mono_class_set_userdata(K,void *);
extern int mono_class_get_userdata_offset(void);
extern uint32_t mono_unity_class_get_data_size(K);
extern MonoVTable *mono_unity_class_try_get_vtable(MonoDomain *, K);
extern void *mono_unity_vtable_get_static_field_data(MonoVTable *);
extern int mono_unity_class_field_is_literal(F);
extern int mono_unity_type_is_static(T),mono_unity_type_is_pointer_type(T);
extern void mono_unity_type_get_name_full_chunked(T,void(*)(void*,void*),void*);
extern int unity_mono_method_is_generic(M),unity_mono_method_is_inflated(M);
extern A *il2cpp_domain_get_assemblies(MonoDomain *,size_t *);
extern uint32_t mono_type_get_attrs(T);
// MonoTypeNameFormat in class-internals.h of the pinned Unity 2019 fork.
enum { MONO_TYPE_NAME_FORMAT_ASSEMBLY_QUALIFIED = 3 };
extern char *mono_type_get_name_full(T,int);

SAME1(I,assembly_get_image,A)
SAME1(A,image_get_assembly,I)
SAME1(const char*,image_get_filename,I)
const char *API(image_get_name)(I i){
    const char *path=mono_image_get_filename(i);
    const char *base=path?strrchr(path,'/'):NULL;
    return base?base+1:mono_image_get_name(i);
}
M API(image_get_entry_point)(I i){
    uint32_t token=mono_image_get_entry_point(i);
    return token?mono_get_method(i,token,NULL):NULL;
}
// Row 1 is <Module>. IL2CPP indexes the first user type at 0.
size_t API(image_get_class_count)(I i){
    int count=mono_image_get_table_rows(i,MONO_TABLE_TYPEDEF);
    return count>1?(size_t)count-1:0;
}
K API(image_get_class)(I i,size_t index){
    return index<API(image_get_class_count)(i)?mono_class_get(i,MONO_TOKEN_TYPE_DEF|(uint32_t)(index+2)):NULL;
}
void API(class_for_each)(void (*visit)(K,void*),void *context){
    size_t count=0;
    A *list=il2cpp_domain_get_assemblies(D,&count);
    if(!list||!count)return;
    A *copy=malloc(count*sizeof(A));
    if(!copy){ERROR("Class enumeration allocation failed");return;}
    memcpy(copy,list,count*sizeof(A));
    for(size_t j=0;j<count;j++){
        I image=mono_assembly_get_image(copy[j]);
        size_t length=API(image_get_class_count)(image);
        for(size_t n=0;n<length;n++){
            K k=API(image_get_class)(image,n);
            if(k)visit(k,context);
        }
    }
    free(copy);
}
SAME1(T,class_enum_basetype,K)
SAME1(bool,class_is_generic,K)
SAME1(bool,class_is_inflated,K)
SAME2(bool,class_is_assignable_from,K,K)
SAME3(bool,class_is_subclass_of,K,K,bool)
bool API(class_has_parent)(K k,K parent){
    for(;k;k=mono_class_get_parent(k))if(k==parent)return true;
    return false;
}
FN1(K,class_from_il2cpp_type,mono_class_from_mono_type,T)
SAME3(K,class_from_name,I,const char*,const char*)
K API(class_from_system_type)(MonoReflectionType *o){return o?mono_class_from_mono_type(mono_reflection_type_get_type(o)):NULL;}
SAME1(K,class_get_element_class,K)
SAME2(MonoEvent*,class_get_events,K,void**)
SAME2(F,class_get_fields,K,void**)
SAME2(K,class_get_nested_types,K,void**)
SAME2(K,class_get_interfaces,K,void**)
SAME2(P,class_get_properties,K,void**)
SAME2(P,class_get_property_from_name,K,const char*)
SAME2(F,class_get_field_from_name,K,const char*)
SAME2(M,class_get_methods,K,void**)
M API(class_get_method_from_name)(K k,const char *name,int count){
    for(;k;k=mono_class_get_parent(k)){
        M result=mono_class_get_method_from_name(k,name,count);
        if(result)return result;
    }
    return NULL;
}
SAME1(const char*,class_get_name,K)
SAME1(const char*,class_get_namespace,K)
SAME1(K,class_get_parent,K)
FN1(K,class_get_declaring_type,mono_class_get_nesting_type,K)
SAME1(int32_t,class_instance_size,K)
SAME1(size_t,class_num_fields,K)
SAME1(bool,class_is_valuetype,K)
SAME2(int32_t,class_value_size,K,uint32_t*)
SAME1(bool,class_is_blittable,K)
SAME1(int,class_get_flags,K)
FN1(bool,class_is_abstract,mono_unity_class_is_abstract,K)
FN1(bool,class_is_interface,mono_unity_class_is_interface,K)
SAME1(int,class_array_element_size,K)
FN1(K,class_from_type,mono_class_from_mono_type,T)
SAME1(T,class_get_type,K)
SAME1(uint32_t,class_get_type_token,K)
SAME1(bool,class_is_enum,K)
SAME1(I,class_get_image,K)
const char *API(class_get_assemblyname)(K k){
    return mono_assembly_name_get_name(mono_assembly_get_name(mono_image_get_assembly(mono_class_get_image(k))));
}
SAME1(int,class_get_rank,K)
FN1(uint32_t,class_get_data_size,mono_unity_class_get_data_size,K)
void *API(class_get_static_field_data)(K k){
    MonoVTable *v=mono_unity_class_try_get_vtable(D,k);
    return v?mono_unity_vtable_get_static_field_data(v):NULL;
}
SAME2(void,class_set_userdata,K,void*)
FN0(int,class_get_userdata_offset,mono_class_get_userdata_offset)

SAME1(int,field_get_flags,F)
SAME1(const char*,field_get_name,F)
SAME1(K,field_get_parent,F)
SAME1(size_t,field_get_offset,F)
SAME1(T,field_get_type,F)
SAME3(void,field_get_value,O,F,void*)
O API(field_get_value_object)(F field,O obj){
    if(!field){ERROR("Missing field for boxed read");return NULL;}
    unsigned flags=mono_field_get_flags(field);
    if(flags&MONO_FIELD_ATTR_STATIC){
        // The unchecked boxed getter asserts on a failed type initializer.
        if(!(flags&MONO_FIELD_ATTR_LITERAL)&&!openksp_init_class(mono_field_get_parent(field)))return NULL;
    }else if(!obj){
        ERROR("Missing target for field %s",mono_field_get_name(field));
        return NULL;
    }
    return mono_field_get_value_object(D,field,obj);
}
SAME3(void,field_set_value,O,F,void*)
static MonoVTable *field_table(F field){
    if(!field||!(mono_field_get_flags(field)&MONO_FIELD_ATTR_STATIC)){
        ERROR("Static field required");return NULL;
    }
    K klass=mono_field_get_parent(field);
    if(!(mono_field_get_flags(field)&MONO_FIELD_ATTR_LITERAL)&&!openksp_init_class(klass))return NULL;
    MonoVTable *vt=mono_class_vtable(D,klass);
    if(!vt)ERROR("Missing vtable for static field %s.%s",mono_class_get_name(klass),mono_field_get_name(field));
    return vt;
}
void API(field_static_get_value)(F f,void *p){
    if(!p){ERROR("Missing static field destination");return;}
    MonoVTable *vt=field_table(f);
    if(vt)mono_field_static_get_value(vt,f,p);
    else if(f){
        // This void API has no exception output. Never leave an uninitialized
        // object pointer or stale value in the caller's buffer after a failure.
        int alignment;
        int size=mono_type_size(mono_field_get_type(f),&alignment);
        if(size>0)memset(p,0,(size_t)size);
    }
}
void API(field_static_set_value)(F f,void *p){
    if(f&&(mono_field_get_flags(f)&MONO_FIELD_ATTR_LITERAL)){
        ERROR("Cannot assign constant %s",mono_field_get_name(f));return;
    }
    MonoVTable *vt=field_table(f);
    if(vt)mono_field_static_set_value(vt,f,p);
}
void API(field_set_value_object)(O o,F f,O value){
    T t=mono_field_get_type(f);
    mono_field_set_value(o,f,value && !mono_type_is_reference(t)?mono_object_unbox(value):value);
}
FN1(bool,field_is_literal,mono_unity_class_field_is_literal,F)

extern MonoMethodSignature *mono_method_signature_checked(M,MonoError *);
MonoMethodSignature *openksp_signature(M m){
    if(!m)return NULL;
    MonoError error;
    MonoMethodSignature *sig=mono_method_signature_checked(m,&error);
    if(!mono_error_ok(&error)){
        K k=mono_method_get_class(m);
        ERROR("Signature %s %s.%s: %s",mono_image_get_name(mono_class_get_image(k)),
              mono_class_get_name(k),mono_method_get_name(m),mono_error_get_message(&error));
        sig=NULL;
    }
    mono_error_cleanup(&error);
    return sig;
}
T API(method_get_return_type)(M m){MonoMethodSignature *s=openksp_signature(m);return s?mono_signature_get_return_type(s):NULL;}
FN1(K,method_get_declaring_type,mono_method_get_class,M)
SAME1(const char*,method_get_name,M)
M API(method_get_from_reflection)(MonoReflectionMethod *o){
    // Mono 5.11 RuntimeMethodInfo starts with the object header and a method handle.
    M method=NULL;
    if(o)memcpy(&method,(char*)o+sizeof(MonoObject),sizeof method);
    return method;
}
MonoReflectionMethod *API(method_get_object)(M m,K k){return mono_method_get_object(D,m,k);}
FN1(bool,method_is_generic,unity_mono_method_is_generic,M)
FN1(bool,method_is_inflated,unity_mono_method_is_inflated,M)
bool API(method_is_instance)(M m){MonoMethodSignature *s=openksp_signature(m);return s && mono_signature_is_instance(s);}
uint32_t API(method_get_param_count)(M m){MonoMethodSignature *s=openksp_signature(m);return s?mono_signature_get_param_count(s):0;}
T API(method_get_param)(M m,uint32_t idx){
    MonoMethodSignature *sig=openksp_signature(m);
    if(!sig||idx>=mono_signature_get_param_count(sig))return NULL;
    void *iter=NULL;
    T param=NULL;
    for(unsigned n=0;n<=idx;n++)param=mono_signature_get_params(sig,&iter);
    return param;
}
SAME1(K,method_get_class,M)
SAME2(uint32_t,method_get_flags,M,uint32_t*)
SAME1(uint32_t,method_get_token,M)
const char *API(method_get_param_name)(M m,uint32_t idx){
    unsigned count=API(method_get_param_count)(m);
    if(idx>=count)return NULL;
    const char **names=calloc(count,sizeof(*names));
    mono_method_get_param_names(m,names);
    const char *result=names[idx];
    free(names);
    return result;
}
SAME1(uint32_t,property_get_flags,P)
SAME1(M,property_get_get_method,P)
SAME1(M,property_get_set_method,P)
SAME1(const char*,property_get_name,P)
SAME1(K,property_get_parent,P)

MonoReflectionType *API(type_get_object)(T t){return mono_type_get_object(D,t);}
SAME1(int,type_get_type,T)
K API(type_get_class_or_element_class)(T t){
    K k=mono_class_from_mono_type(t);
    int kind=mono_type_get_type(t);
    return k && (kind==MONO_TYPE_ARRAY||kind==MONO_TYPE_SZARRAY)?mono_class_get_element_class(k):k;
}
SAME1(char*,type_get_name,T)
void API(type_get_name_chunked)(T t,void (*f)(void*,void*),void *p){mono_unity_type_get_name_full_chunked(t,f,p);}
SAME1(bool,type_is_byref,T)
SAME1(uint32_t,type_get_attrs,T)
FN2(bool,type_equals,mono_metadata_type_equal,T,T)
char *API(type_get_assembly_qualified_name)(T t){return mono_type_get_name_full(t,MONO_TYPE_NAME_FORMAT_ASSEMBLY_QUALIFIED);}
FN1(bool,type_is_static,mono_unity_type_is_static,T)
FN1(bool,type_is_pointer_type,mono_unity_type_is_pointer_type,T)

SAME1(CA,custom_attrs_from_class,K)
SAME1(CA,custom_attrs_from_method,M)
bool API(custom_attrs_has_attr)(CA attrs,K k){return attrs&&k&&mono_custom_attrs_has_attr(attrs,k);}
static MonoArray *attributes(CA attrs,K k){
    if(!attrs)return NULL;
    MonoError error;
    MonoArray *result=mono_custom_attrs_construct_by_type(attrs,k,&error);
    if(!mono_error_ok(&error)){
        ERROR("Attribute %s: %s",k?mono_class_get_name(k):"list",mono_error_get_message(&error));
        result=NULL;
    }
    mono_error_cleanup(&error);
    return result;
}
O API(custom_attrs_get_attr)(CA attrs,K k){
    if(!API(custom_attrs_has_attr)(attrs,k))return NULL;
    MonoArray *a=attributes(attrs,k);
    return a && mono_array_length(a)?mono_array_get(a,O,0):NULL;
}
MonoArray *API(custom_attrs_construct)(CA attrs){return attributes(attrs,NULL);}
SAME1(void,custom_attrs_free,CA)
static bool has(CA attrs,K klass){
    if(!attrs)return false;
    bool result=mono_custom_attrs_has_attr(attrs,klass);
    mono_custom_attrs_free(attrs);
    return result;
}
bool API(class_has_attribute)(K k,K attr){return has(mono_custom_attrs_from_class(k),attr);}
bool API(method_has_attribute)(M m,K attr){return has(mono_custom_attrs_from_method(m),attr);}
bool API(field_has_attribute)(F f,K attr){return has(mono_custom_attrs_from_field(mono_field_get_parent(f),f),attr);}
