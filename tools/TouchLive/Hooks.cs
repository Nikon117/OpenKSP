// SPDX-License-Identifier: GPL-3.0-or-later
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // A payload can extend these hooks for UI without changing the bridge.
    internal static partial class Hooks
    {
        static partial void DrawOverlay();
        static partial void CloseOverlay();
        static partial void CheckBusy(ref bool busy);

        internal static bool Idle
        {
            get { bool busy = false; CheckBusy(ref busy); return !busy; }
        }

        internal static void Stop() { CloseOverlay(); }

        internal static void Render()
        {
            DrawOverlay();
        }
    }
}
