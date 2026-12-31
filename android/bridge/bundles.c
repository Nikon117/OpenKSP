// SPDX-License-Identifier: GPL-3.0-or-later
#include "player.h"
#include <limits.h>

// The startup loaders provide a list of verified originals and converted
// files. No remote URLs, partial reads, consumer-specified checksums or
// unrecognized paths may be redirected.
static S routed(S path,bool url){
    const char *routes=getenv("OPENKSP_BUNDLES");
    if(!routes || !*routes || !path)return path;
    char *utf8=mono_string_to_utf8(path);
    if(!utf8)return path;
    const char *local=utf8;
    if(url){
        if(strncmp(local,"file:///",8)){mono_free(utf8);return path;}
        local+=7;
    }
    char resolved[PATH_MAX];
    // Lifecycle sets the working directory to the user's game root. Resolve
    // ordinary relative names there, then require the exact published path.
    if(*local && realpath(local,resolved) && strstr(resolved,"/GameData/")){
        size_t length=strlen(resolved);
        for(const char *r=routes,*end;r && *r;r=end+1){
            end=strchr(r,'\n');
            if(!end)break;
            const char *tab=memchr(r,'\t',(size_t)(end-r));
            if(!tab || (size_t)(tab-r)!=length || memcmp(r,resolved,length))continue;
            char dest[PATH_MAX+8];
            int n=snprintf(dest,sizeof dest,"%s%.*s",url?"file://":"",(int)(end-tab-1),tab+1);
            if(n>0 && (size_t)n<sizeof dest){
                INFO("Android bundle %s -> %s",utf8,dest);
                path=mono_string_new(D,dest);
            }
            break;
        }
    }
    mono_free(utf8);
    return path;
}
typedef O (*load_fn)(S,uint32_t,uint64_t);
static load_fn sync_load,async_load;
static int (*set_url)(O,S);
static O load(S path,uint32_t crc,uint64_t offset){
    return sync_load(crc||offset?path:routed(path,false),crc,offset);
}
static O load_async(S path,uint32_t crc,uint64_t offset){
    return async_load(crc||offset?path:routed(path,false),crc,offset);
}
static int request_url(O request,S url){return set_url(request,routed(url,true));}

// Preserve the API chosen by the caller, including synchronous vs asynchronous
// reads. A missing index, a nonzero checksum or a partial stream passes through.
// Using the existing Mono assembly also permits earlier managed hosts to start.
static O routed_input(O source,uint32_t crc,const char *method){
    if(!source || crc)return source;
    const char *routes=getenv("OPENKSP_BUNDLES");
    if(!routes || !*routes)return source;
    I image=mono_image_loaded("OpenKSP.Bridge");
    if(!image)image=mono_image_loaded("OpenKSP.Bridge.dll");
    if(!image)return source;
    K resolver=mono_class_from_name(image,"OpenKSP","BundleInputs");
    M callback=resolver?mono_class_get_method_from_name(resolver,method,1):NULL;
    if(!callback)return source;
    O exc=NULL;
    void *args[]={source};
    O result=mono_runtime_invoke(callback,NULL,args,&exc);
    if(exc){
        ERROR("Failed to resolve local bundle %s",method);
        mono_print_unhandled_exception(exc);
        return source;
    }
    return result?result:source;
}
typedef O (*bytes_fn)(O,uint32_t);
typedef O (*reader_fn)(O,uint32_t,uint32_t);
static bytes_fn sync_bytes,async_bytes;
static reader_fn sync_reader,async_reader;
static O load_bytes(O data,uint32_t crc){
    return sync_bytes(routed_input(data,crc,"Bytes"),crc);
}
static O load_bytes_async(O data,uint32_t crc){
    return async_bytes(routed_input(data,crc,"Bytes"),crc);
}
static O load_reader(O reader,uint32_t crc,uint32_t buffer){
    return sync_reader(routed_input(reader,crc,"Reader"),crc,buffer);
}
static O load_reader_async(O reader,uint32_t crc,uint32_t buffer){
    return async_reader(routed_input(reader,crc,"Reader"),crc,buffer);
}
const void *openksp_bundle_call(const char *name,const void *method){
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromFile_Internal")){
        sync_load=(load_fn)method;return load;
    }
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromFileAsync_Internal")){
        async_load=(load_fn)method;return load_async;
    }
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromMemory_Internal")){
        sync_bytes=(bytes_fn)method;return load_bytes;
    }
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromMemoryAsync_Internal")){
        async_bytes=(bytes_fn)method;return load_bytes_async;
    }
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromStreamInternal")){
        sync_reader=(reader_fn)method;return load_reader;
    }
    if(!strcmp(name,"UnityEngine.AssetBundle::LoadFromStreamAsyncInternal")){
        async_reader=(reader_fn)method;return load_reader_async;
    }
    if(!strcmp(name,"UnityEngine.Networking.UnityWebRequest::SetUrl")){
        set_url=(int(*)(O,S))method;return request_url;
    }
    return method;
}
