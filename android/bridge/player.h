// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <stdbool.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <android/log.h>
#include <mono/jit/jit.h>
#include <mono/metadata/assembly.h>
#include <mono/metadata/appdomain.h>
#include <mono/metadata/attrdefs.h>
#include <mono/metadata/exception.h>
#include <mono/metadata/reflection.h>
#include <mono/metadata/debug-helpers.h>
#include <mono/metadata/mono-config.h>
#include <mono/metadata/threads.h>
#include <mono/utils/mono-logger.h>
#define INFO(...) __android_log_print(ANDROID_LOG_INFO,"OpenKSP.Mono",__VA_ARGS__)
#define ERROR(...) __android_log_print(ANDROID_LOG_ERROR,"OpenKSP.Mono",__VA_ARGS__)
#define API(name) il2cpp_##name
#define D mono_domain_get()
#define FN0(ret,n,m) ret API(n)(void){return m();}
#define FN1(ret,n,m,A) ret API(n)(A a){return m(a);}
#define FN2(ret,n,m,A,B) ret API(n)(A a,B b){return m(a,b);}
#define FN3(ret,n,m,A,B,C) ret API(n)(A a,B b,C c){return m(a,b,c);}
#define SAME1(ret,n,A) FN1(ret,n,mono_##n,A)
#define SAME2(ret,n,A,B) FN2(ret,n,mono_##n,A,B)
#define SAME3(ret,n,A,B,C) FN3(ret,n,mono_##n,A,B,C)
typedef MonoClass *K;
typedef MonoClassField *F;
typedef MonoType *T;
typedef MonoObject *O;
typedef MonoMethod *M;
typedef MonoImage *I;
typedef MonoAssembly *A;
typedef MonoString *S;
typedef MonoCustomAttrInfo *CA;
typedef MonoProperty *P;
extern MonoDomain *player_domain;
extern const char *player_managed_dir(void);
extern MonoMethodSignature *openksp_signature(M method);
extern bool openksp_init_class(K klass);
