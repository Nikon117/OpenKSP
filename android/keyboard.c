// SPDX-License-Identifier: GPL-3.0-or-later
#include <jni.h>
#include <pthread.h>
#include <stdio.h>
static char keymap[512];

JNIEXPORT void JNICALL Java_org_openksp_nativeplayer_NativeApplication_configureKeyboard(
        JNIEnv *env, jclass cls, jstring value) {
    const char *text=(*env)->GetStringUTFChars(env,value,NULL);
    if (text) {
        snprintf(keymap,sizeof keymap,"%s",text);
        (*env)->ReleaseStringUTFChars(env,value,text);
    }
}

// KSP copies the layout string immediately. The buffer stays valid for this process.
__attribute__((visibility("default"))) const char *GetKeyboardInfo(void) { return keymap; }

// Android delivers key events on the UI thread. Unity samples both keys together
// on its first call each frame, even if a game query precedes the Update hook.
typedef struct {
    unsigned held, down, up;
} KeyState;

static pthread_mutex_t key_lock = PTHREAD_MUTEX_INITIALIZER;
static KeyState pending, current;
static int current_frame, frame_valid;

static unsigned key_bit(int code) {
    switch (code) {
        case 301: return 1u;  // Unity KeyCode.CapsLock
        case 277: return 2u;  // Unity KeyCode.Insert
        default: return 0u;
    }
}

JNIEXPORT void JNICALL Java_com_unity3d_player_OpenKSPPlayer_recordKey(
        JNIEnv *env, jclass cls, jint code, jboolean pressed) {
    (void)env;
    (void)cls;
    const unsigned bit = key_bit(code);
    if (!bit) return;
    pthread_mutex_lock(&key_lock);
    // Accumulate transitions independently so a complete tap survives one frame.
    if (pressed) {
        pending.down |= bit & ~pending.held;
        pending.held |= bit;
    } else {
        pending.up |= bit & pending.held;
        pending.held &= ~bit;
    }
    pthread_mutex_unlock(&key_lock);
}

JNIEXPORT void JNICALL Java_com_unity3d_player_OpenKSPPlayer_clearKeys(
        JNIEnv *env, jclass cls) {
    (void)env;
    (void)cls;
    pthread_mutex_lock(&key_lock);
    // Keep the frame stamp. New presses after regaining focus still wait for
    // the next frame if this one was already sampled.
    pending = current = (KeyState){0};
    pthread_mutex_unlock(&key_lock);
}

static void advance_locked(int frame) {
    if (frame_valid && current_frame == frame) return;
    current = pending;
    pending.down = pending.up = 0;
    current_frame = frame;
    frame_valid = 1;
}

// Called every Update, including frames in which the game reads neither key.
__attribute__((visibility("default"))) void OpenKSPNextFrame(int frame) {
    pthread_mutex_lock(&key_lock);
    advance_locked(frame);
    pthread_mutex_unlock(&key_lock);
}

__attribute__((visibility("default"))) int OpenKSPReadKey(int keyCode, int phase, int frame) {
    const unsigned bit = key_bit(keyCode);
    if (!bit || phase < 0 || phase > 2) return 0;
    pthread_mutex_lock(&key_lock);
    advance_locked(frame);
    const unsigned bits = phase == 0 ? current.held : phase == 1 ? current.down : current.up;
    pthread_mutex_unlock(&key_lock);
    return (bits & bit) != 0;
}
