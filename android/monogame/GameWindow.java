// SPDX-License-Identifier: GPL-3.0-or-later
package com.unity3d.player;

import android.os.Build;
import android.view.View;
import android.view.Window;
import android.view.WindowInsets;
import android.view.WindowInsetsController;

/** The gesture handle otherwise covers the heading at the bottom of the navball. */
final class GameWindow {
    private GameWindow() {}

    @SuppressWarnings("deprecation")
    static void attach(Window window) {
        // Unity 2019 rewrites the decor flags when KSP applies the desktop
        // FULLSCREEN setting. Keep the immersive flags on Android's content
        // container so they survive a later change on the decor or player.
        View content = window.findViewById(android.R.id.content);
        content.setSystemUiVisibility(content.getSystemUiVisibility()
                | View.SYSTEM_UI_FLAG_IMMERSIVE_STICKY
                | View.SYSTEM_UI_FLAG_LAYOUT_STABLE
                | View.SYSTEM_UI_FLAG_LAYOUT_FULLSCREEN
                | View.SYSTEM_UI_FLAG_LAYOUT_HIDE_NAVIGATION
                | View.SYSTEM_UI_FLAG_FULLSCREEN
                | View.SYSTEM_UI_FLAG_HIDE_NAVIGATION);
    }

    @SuppressWarnings("deprecation")
    static void enter(Window window) {
        // Run after Unity processes focus, including returns from its text dialog.
        // Leave the IME alone and keep system navigation accessible by swiping.
        if (Build.VERSION.SDK_INT >= 30) {
            WindowInsetsController bars = window.getInsetsController();
            if (bars != null) {
                bars.setSystemBarsBehavior(WindowInsetsController.BEHAVIOR_SHOW_TRANSIENT_BARS_BY_SWIPE);
                bars.hide(WindowInsets.Type.systemBars());
            }
        } else {
            attach(window);
        }
    }
}
