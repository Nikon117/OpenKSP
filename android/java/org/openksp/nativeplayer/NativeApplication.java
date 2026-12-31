// SPDX-License-Identifier: GPL-3.0-or-later
package org.openksp.nativeplayer;

import android.os.Build;
import android.view.InputDevice;
import android.view.KeyEvent;
import java.util.Locale;
import android.util.Log;
import android.app.Application;

public final class NativeApplication extends Application {
    private static native void configureKeyboard(String xkb);
    @Override public void onCreate() {
        super.onCreate();
        System.loadLibrary("keyboard");
        configureKeyboard(layout());
    }
    private static String layout() {
        for (int id : InputDevice.getDeviceIds()) {
            InputDevice dev = InputDevice.getDevice(id);
            if(dev==null || dev.isVirtual() || dev.getKeyboardType()!=InputDevice.KEYBOARD_TYPE_ALPHABETIC)
                continue;
            String family="qwerty";
            if(Build.VERSION.SDK_INT>=33) {
                int q=dev.getKeyCodeForKeyLocation(KeyEvent.KEYCODE_Q);
                int y=dev.getKeyCodeForKeyLocation(KeyEvent.KEYCODE_Y);
                if (q==KeyEvent.KEYCODE_A) family="azerty";
                else if(y==KeyEvent.KEYCODE_Z) family="qwertz";
                else if(q==KeyEvent.KEYCODE_APOSTROPHE) family="dvorak";
            }
            String lang=Locale.getDefault().getCountry().toLowerCase(Locale.ROOT);
            if(!lang.matches("[a-z]{2}")) lang="";
            Log.i("OpenKSP.Input","Keyboard family="+family+" system region="+lang);
            return "xkb_keymap {\nxkb_keycodes { include \"evdev+aliases("+family+")\" };\n"+
                    "xkb_symbols { include \"pc+"+lang+"+inet(evdev)\" };\n};\n";
        }
        Log.i("OpenKSP.Input","No physical alphabetic keyboard attached");
        return "";
    }
}
