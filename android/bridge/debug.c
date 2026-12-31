// SPDX-License-Identifier: GPL-3.0-or-later
// Diagnostics for the Android Mono player. A frame contains one managed method,
// matching the Unity 2019 API. Do not expose internal MonoStackFrameInfo memory.
#include "player.h"
#include <inttypes.h>
#include <limits.h>
#include <pthread.h>
#include <stdatomic.h>
#include <mono/metadata/loader.h>
#include <mono/metadata/mono-debug.h>
#include <mono/metadata/profiler.h>
#include <mono/utils/mono-counters.h>

typedef struct { M method; } Frame;
typedef void (*FrameVisitor)(const Frame *, void *);
typedef void (*Code)(void);
typedef size_t (*Backtrace)(Code *, size_t);
typedef struct { Code method; int32_t size; const char *file; } MethodDebug;

// Attach and detach events run on the affected thread. The non-moving Boehm
// collector keeps attached threads rooted. Do not call Mono under this lock.
typedef struct { uintptr_t tid; MonoThread *thread; } ThreadEntry;
static ThreadEntry *entries;
static size_t count, capacity;
static pthread_mutex_t threads_lock = PTHREAD_MUTEX_INITIALIZER;
static pthread_key_t snapshot_key;
static bool tracking;
static atomic_uint_fast64_t allocations;
static bool track_allocations;

static void attached(MonoProfiler *prof, uintptr_t id) {
    (void)prof;
    if (!D) { ERROR("Mono thread attached without a domain"); return; }
    MonoThread *thread = mono_thread_current();
    pthread_mutex_lock(&threads_lock);
    if (count == capacity) {
        size_t next = capacity ? 2 * capacity : 16;
        ThreadEntry *p = realloc(entries, next * sizeof(*p));
        if (!p) {
            pthread_mutex_unlock(&threads_lock);
            ERROR("Cannot track attached thread");
            return;
        }
        entries = p;
        capacity = next;
    }
    entries[count++] = (ThreadEntry){ id, thread };
    pthread_mutex_unlock(&threads_lock);
}

static void detached(MonoProfiler *prof, uintptr_t id) {
    (void)prof;
    pthread_mutex_lock(&threads_lock);
    for (size_t i = 0; i < count; ++i) {
        if (entries[i].tid != id) continue;
        entries[i] = entries[--count];
        break;
    }
    pthread_mutex_unlock(&threads_lock);
}

static void allocated(MonoProfiler *prof, O object) {
    (void)prof;
    (void)object;
    atomic_fetch_add_explicit(&allocations, 1, memory_order_relaxed);
}

// Called before mono_jit_init_version. Allocation profiling changes the hot
// allocation path, so only enable it in a dedicated profiling run.
void openksp_debug_init(void) {
    if (tracking) return;
    if (pthread_key_create(&snapshot_key, free)) {
        ERROR("No TLS slot for Mono thread snapshots");
        return;
    }
    MonoProfilerHandle profiler = mono_profiler_create(NULL);
    mono_profiler_set_thread_started_callback(profiler, attached);
    mono_profiler_set_thread_stopping_callback(profiler, detached);
    const char *option = getenv("OPENKSP_MONO_STATS");
    if (option && !strcmp(option, "1")) {
        track_allocations = mono_profiler_enable_allocations();
        if (track_allocations) mono_profiler_set_gc_allocation_callback(profiler, allocated);
        else ERROR("Mono allocation profiler unavailable");
    }
    tracking = true;
}

MonoThread **API(thread_get_all_attached_threads)(size_t *size) {
    if (!size) return NULL;
    *size = 0;
    if (!tracking || !player_domain) return NULL;
    // Same lifetime as other per-thread query results: until the next query.
    void *previous = pthread_getspecific(snapshot_key);
    pthread_mutex_lock(&threads_lock);
    MonoThread **result = calloc(count + 1, sizeof(*result));
    if (result) {
        for (size_t i = 0; i < count; ++i) result[i] = entries[i].thread;
        *size = count;
    }
    pthread_mutex_unlock(&threads_lock);
    if (!result || pthread_setspecific(snapshot_key, result)) {
        free(result);
        *size = 0;
        ERROR("Cannot allocate Mono thread snapshot");
        return NULL;
    }
    free(previous);
    return result;
}

static _Atomic(Backtrace) custom_trace;
static _Thread_local bool inside_trace;
void API(override_stack_backtrace)(Backtrace callback) {
    atomic_store(&custom_trace, callback);
}

typedef struct {
    FrameVisitor visitor;
    void *context;
    int32_t depth;
    int32_t target;
    Frame *output;
} Walk;

static mono_bool visit(M method, int32_t native, int32_t il, mono_bool managed, void *context) {
    (void)native;
    (void)il;
    Walk *walk = context;
    if (!managed || !method) return false;
    Frame frame = { method };
    if (walk->visitor) walk->visitor(&frame, walk->context);
    if (walk->output && walk->depth == walk->target) {
        *walk->output = frame;
        return true;
    }
    ++walk->depth;
    return false;
}

static void walk_stack(Walk *walk) {
    if (!player_domain || !D) return;
    Backtrace trace = atomic_load(&custom_trace);
    if (trace && !inside_trace) {
        // Unity's optional native unwinder reports PCs. Resolve JIT code only;
        // ordinary engine/Android addresses are not Mono methods.
        inside_trace = true;
        Code pcs[256];
        const size_t limit = sizeof(pcs) / sizeof(pcs[0]);
        size_t length = trace(pcs, limit);
        if (length >= limit) ERROR("Native trace reached its %zu frame limit", limit);
        for (size_t i = 0; i < length && i < limit; ++i) {
            MonoJitInfo *info = pcs[i] ? mono_jit_info_table_find(D, (char *)pcs[i]) : NULL;
            if (info && visit(mono_jit_info_get_method(info), 0, 0, true, walk)) break;
        }
        inside_trace = false;
        if (walk->depth || (walk->output && walk->output->method)) return;
    }
    // No IL offset is exposed by Unity 2019. The no-IL walk still reports
    // managed methods even without a PDB or an attached debugger.
    mono_stack_walk_no_il(visit, walk);
}

void API(current_thread_walk_frame_stack)(FrameVisitor func, void *context) {
    if (func) walk_stack(&(Walk){ .visitor = func, .context = context });
}
bool API(current_thread_get_frame_at)(int32_t offset, Frame *frame) {
    if (!frame) return false;
    frame->method = NULL;
    if (offset < 0) return false;
    walk_stack(&(Walk){ .output = frame, .target = offset });
    return frame->method != NULL;
}
bool API(current_thread_get_top_frame)(Frame *frame) {
    return API(current_thread_get_frame_at)(0, frame);
}
int32_t API(current_thread_get_stack_depth)(void) {
    Walk walk = {0};
    walk_stack(&walk);
    return walk.depth;
}

static bool current(MonoThread *thread) {
    if (!thread || !player_domain || !D) return false;
    if (thread == mono_thread_current()) return true;
    ERROR("Remote thread stack unavailable through Mono's public stack walker");
    return false;
}
void API(thread_walk_frame_stack)(MonoThread *thread, FrameVisitor func, void *context) {
    if (current(thread)) API(current_thread_walk_frame_stack)(func, context);
}
bool API(thread_get_frame_at)(MonoThread *thread, int32_t offset, Frame *frame) {
    if (frame) frame->method = NULL;
    return current(thread) && API(current_thread_get_frame_at)(offset, frame);
}
bool API(thread_get_top_frame)(MonoThread *thread, Frame *frame) {
    return API(thread_get_frame_at)(thread, 0, frame);
}
int32_t API(thread_get_stack_depth)(MonoThread *thread) {
    return current(thread) ? API(current_thread_get_stack_depth)() : 0;
}

bool API(debug_get_method_info)(M method, MethodDebug *out) {
    static _Thread_local char path[PATH_MAX];
    if (!out) return false;
    *out = (MethodDebug){0};
    if (!method || !player_domain || !D || !mono_debug_enabled()) return false;
    MonoDebugMethodJitInfo *debug = mono_debug_find_method(method, D);
    if (!debug) return false;
    if (debug->code_start && debug->code_size && debug->code_size <= INT32_MAX) {
        out->method = (Code)debug->code_start;
        out->size = (int32_t)debug->code_size;
        MonoDebugSourceLocation *loc = mono_debug_lookup_source_location(method, debug->prologue_end, D);
        if (loc) {
            if (loc->source_file && strlen(loc->source_file) < sizeof(path))
                out->file = strcpy(path, loc->source_file);
            mono_debug_free_source_location(loc);
        }
    }
    mono_debug_free_method_jit_info(debug);
    return out->method != NULL;
}

// The Mono debugger agent copies this transport table. Unity's Android
// transport has the same seven fields, in this order, in the 2019 headers.
typedef struct {
    const char *name;
    void (*connect)(const char *);
    int (*wait_for_attach)(void);
    void (*close1)(void);
    void (*close2)(void);
    int (*send)(void *, int);
    int (*recv)(void *, int);
} Transport;
extern void mono_debugger_agent_register_transport(Transport *);
extern void mono_debugger_agent_parse_options(char *);
static const char *transport_name;

void API(register_debugger_agent_transport)(Transport *transport) {
    if (player_domain || transport_name || !transport || !transport->name || !*transport->name ||
        !transport->connect || !transport->wait_for_attach || !transport->close1 || !transport->close2 ||
        !transport->send || !transport->recv) {
        ERROR("Mono debugger requires a complete initial Unity transport");
        return;
    }
    mono_debugger_agent_register_transport(transport);
    transport_name = transport->name;
}
bool API(is_debugger_attached)(void) {
    return player_domain && mono_is_debugger_attached();
}

// Mono's option parser can terminate the process on unknown arguments.
// Validate the Unity transport settings before handing them to the parser.
static bool valid_options(char *options) {
    bool transport = false, address = false, server = false;
    char *item;
    while ((item = strsep(&options, ","))) {
        char *value = strchr(item, '=');
        if (!value || !value[1]) return false;
        *value++ = 0;
        if (!strcmp(item, "transport")) {
            if (!transport_name || strcmp(value, transport_name)) return false;
            transport = true;
        } else if (!strcmp(item, "address")) {
            address = true;
        } else if (!strcmp(item, "server") || !strcmp(item, "suspend") || !strcmp(item, "onuncaught")) {
            if (strcmp(value, "y") && strcmp(value, "n")) return false;
            if (!strcmp(item, "server")) server = value[0] == 'y';
        } else if (!strcmp(item, "embedding") || !strcmp(item, "timeout") ||
                   !strcmp(item, "keepalive") || !strcmp(item, "loglevel")) {
            if (strspn(value, "0123456789") != strlen(value)) return false;
        } else return false;
    }
    return transport && (address || server);
}
void API(debugger_set_agent_options)(const char *options) {
    if (!options || !*options) return;
    char *copy = strdup(options);
    if (copy && !player_domain && !getenv("MONO_SDB_ENV_OPTIONS") && valid_options(copy)) {
        strcpy(copy, options);
        mono_debugger_agent_parse_options(copy);
    } else {
        ERROR("Cannot apply Mono debugger options without a supported Unity transport before startup");
    }
    free(copy);
}

bool API(stats_dump_to_file)(const char *path) {
    if (!path || !*path || !player_domain) return false;
    FILE *stream = fopen(path, "w");
    if (!stream) { ERROR("Cannot write Mono stats to %s", path); return false; }
    fprintf(stream, "Mono GC heap bytes: %" PRId64 "\nMono GC used bytes: %" PRId64 "\n",
            mono_gc_get_heap_size(), mono_gc_get_used_size());
    if (track_allocations)
        fprintf(stream, "Mono allocations: %" PRIuFAST64 "\n", atomic_load(&allocations));
    mono_counters_dump(MONO_COUNTER_SECTION_MASK, stream);
    bool ok = !ferror(stream);
    return fclose(stream) == 0 && ok;
}

typedef struct { const char *name; bool found; uint64_t value; } Sample;
static mono_bool sample(MonoCounter *counter, void *data) {
    Sample *result = data;
    if (strcmp(result->name, mono_counter_get_name(counter))) return true;
    int value;
    if (mono_counter_get_type(counter) == MONO_COUNTER_INT &&
        mono_counters_sample(counter, &value, sizeof(value)) == sizeof(value) && value >= 0) {
        result->value = (uint64_t)value;
        result->found = true;
    }
    return false;
}
uint64_t API(stats_get_value)(int stat) {
    if (!player_domain) return 0;
    if (stat == 0 && track_allocations) return atomic_load(&allocations);
    // IL2CPP_STAT_GENERIC_INSTANCE_COUNT. Do not report bytes as methods,
    // initialized classes as loaded classes, or GC heap size as object count.
    if (stat == 4) {
        Sample s = { .name = "MonoClassGenericInst count" };
        mono_counters_foreach(sample, &s);
        if (s.found) return s.value;
    }
    ERROR("Mono statistic %d unavailable from the enabled profiler and public counters", stat);
    return 0;
}
