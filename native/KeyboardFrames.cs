// SPDX-License-Identifier: GPL-3.0-or-later
using System.Runtime.InteropServices;
using UnityEngine;

namespace OpenKSP
{
    [DefaultExecutionOrder(-32000)]
    public sealed class KeyboardFrames : MonoBehaviour
    {
        [DllImport("keyboard")]
        private static extern void OpenKSPNextFrame(int frame);

        private void Update()
        {
            OpenKSPNextFrame(Time.frameCount);
            ScreenModes.Observe();
#if OPENKSP_TOUCH
            TouchLayer.Surface.Update();
#endif
        }
#if OPENKSP_TOUCH
        private void FixedUpdate() => TouchLayer.Bindings.FixedTick();
#if OPENKSP_LIVE
        private void OnGUI() => TouchLayer.Surface.Render();
#endif
        private void OnApplicationPause(bool paused) { if (paused) TouchLayer.Surface.Cancel(); }
        private void OnApplicationFocus(bool focused) { if (!focused) TouchLayer.Surface.Cancel(); }
        private void OnDisable() => TouchLayer.Surface.Cancel();
#endif
    }
}
