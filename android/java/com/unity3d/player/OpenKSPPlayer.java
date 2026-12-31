// SPDX-License-Identifier: GPL-3.0-or-later
package com.unity3d.player;

import android.Manifest;
import android.content.Context;
import android.content.pm.PackageManager;
import android.os.Build;
import android.util.Log;
import android.view.KeyEvent;
import android.telephony.TelephonyManager;

/** Keep the normal Unity lifecycle when Android restricts phone-state events. */
public final class OpenKSPPlayer extends UnityPlayer {
    private static native void recordKey(int keyCode, boolean pressed);
    static native void clearKeys();

    // Unity 2019 Android does not surface these desktop KeyCodes consistently.
    // Never remap ordinary typing or application shortcuts to a spare key.
    static boolean handleExtendedKey(KeyEvent event) {
        int key;
        switch (event.getKeyCode()) {
            case KeyEvent.KEYCODE_CAPS_LOCK: key = 301; break;
            case KeyEvent.KEYCODE_INSERT: key = 277; break;
            default: return false;
        }
        int action = event.getAction();
        if (action != KeyEvent.ACTION_DOWN && action != KeyEvent.ACTION_UP) return false;
        if (event.getRepeatCount() == 0 || action == KeyEvent.ACTION_UP) {
            recordKey(key, action == KeyEvent.ACTION_DOWN);
            Log.d("OpenKSP.Input", "Desktop key " + key + " action=" + action);
        }
        return true;
    }

    public OpenKSPPlayer(Context context, IUnityPlayerLifecycleEvents events) {
        super(context, events);
    }

    @Override protected void addPhoneCallListener() {
        // On recent Android releases the old listener requires a phone permission.
        // Test before calling Unity: it sets its "registered" bit before listen().
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S &&
                getContext().checkSelfPermission(Manifest.permission.READ_PHONE_STATE)
                        != PackageManager.PERMISSION_GRANTED) {
            Log.i("OpenKSP.Lifecycle", "Phone state unavailable, keeping Android audio policy");
            return;
        }
        if (getContext().getSystemService(TelephonyManager.class) == null) return;
        try {
            super.addPhoneCallListener();
        } catch (SecurityException denied) {
            Log.w("OpenKSP.Lifecycle", "Android denied the optional call listener", denied);
        }
    }
}
