// SPDX-License-Identifier: GPL-3.0-or-later
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // Only the controls payload can claim a touch before gesture recognition.
    public static class Surface
    {
        static string mode, subject;
        static bool blocked, typing, zoomModifier;
        static Rect area;

        public static void Cancel()
        {
#if OPENKSP_CONTROLS
            Hooks.CancelPad();
#endif
            Pointer.Reset();
            Bindings.Reset();
            zoomModifier = false;
        }

        internal static float GestureScale(Rect safe, float dpi)
        {
            return Mathf.Min(safe.width / 990f, safe.height / 636f *
                Mathf.Clamp(dpi > 0 ? dpi / 440f : 1f, .94f, 1.1f));
        }

        public static void Update()
        {
            Contexts.Refresh();
            Rect safe = Screen.safeArea;
            if (safe.width < 1 || safe.height < 1) safe = new Rect(0, 0, Screen.width, Screen.height);
            bool stop = Contexts.Locked || Contexts.TextEntry;
            if (mode != Contexts.Mode || subject != Contexts.Subject || area != safe ||
                blocked != stop || typing != Contexts.TextEntry)
            {
                Cancel();
                mode = Contexts.Mode;
                subject = Contexts.Subject;
                area = safe;
                blocked = stop;
                typing = Contexts.TextEntry;
                Debug.Log("OpenKSP.Touch " + mode + " locked=" + blocked + " text=" + typing + " safe=" + safe);
            }
            Pointer.Begin(mode != "Loading");
            if (mode != "Loading")
            {
                float scale = GestureScale(safe, Screen.dpi);
#if OPENKSP_CONTROLS
                Hooks.BeginPad(safe, blocked);
#endif
                for (int i = 0, n = Input.touchCount; i < n; ++i)
                {
                    var t = Input.GetTouch(i);
#if OPENKSP_CONTROLS
                    if (Hooks.TakeTouch(t)) continue;
#endif
                    if (t.phase == TouchPhase.Began)
                        Pointer.Start(t.fingerId, t.position, !blocked && Contexts.IsEditor);
                    bool cancel = t.phase == TouchPhase.Canceled;
                    Pointer.Sample(t.fingerId, t.position, cancel || t.phase == TouchPhase.Ended, cancel, scale);
                }
#if OPENKSP_CONTROLS
                Hooks.EndPad();
#endif
                Pointer.End(scale);
                if (zoomModifier != Pointer.VabZoom)
                {
                    zoomModifier = Pointer.VabZoom;
                    Bindings.Hold("Editor_zoomScrollModifier", zoomModifier);
                }
            }
            Bindings.Tick(Time.frameCount);
        }
    }
}
