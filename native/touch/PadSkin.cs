// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Globalization;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    // A value type so two placements of one action never share edits.
    [Serializable]
    internal struct PadSkin
    {
        internal Color32 normal, active;
        internal byte opacity, plate;

        internal static PadSkin Default
        {
            get { return new PadSkin { normal = new Color32(255,255,255,255),
                active = new Color32(102,255,228,255), opacity = 245, plate = 255 }; }
        }

        internal int Get(int index)
        {
            switch (index)
            {
                case 0: return normal.r;
                case 1: return normal.g;
                case 2: return normal.b;
                case 3: return active.r;
                case 4: return active.g;
                case 5: return active.b;
                case 6: return opacity;
                case 7: return plate;
                default: throw new ArgumentOutOfRangeException("index");
            }
        }

        internal void Set(int index, int value)
        {
            byte b = (byte)Math.Max(0, Math.Min(255, value));
            switch (index)
            {
                case 0: normal.r = b; break;
                case 1: normal.g = b; break;
                case 2: normal.b = b; break;
                case 3: active.r = b; break;
                case 4: active.g = b; break;
                case 5: active.b = b; break;
                case 6: opacity = b; break;
                case 7: plate = b; break;
                default: throw new ArgumentOutOfRangeException("index");
            }
        }

        internal string Pack()
        {
            var bytes = new byte[8];
            for (int i=0; i<8; i++) bytes[i] = (byte)Get(i);
            return BitConverter.ToString(bytes).Replace("-", "");
        }

        internal static bool Unpack(string value, out PadSkin result)
        {
            result = Default;
            if (value == null || value.Length != 16) return false;
            var s = Default;
            for (int i=0; i<8; i++)
            {
                byte b;
                if (!byte.TryParse(value.Substring(i*2,2), NumberStyles.AllowHexSpecifier,
                                   CultureInfo.InvariantCulture, out b)) return false;
                s.Set(i, b);
            }
            result = s;
            return true;
        }
    }

    internal static class PadGeometry
    {
        internal static float Throttle(float y, float top, float bottom)
        {
            return Math.Max(0f, Math.Min(1f, (bottom-y)/(bottom-top)));
        }
        internal static bool Hit(Vector2 local, float side, bool square)
        {
            float r = side * .5f;
            return square ? Math.Abs(local.x) <= r && Math.Abs(local.y) <= r : local.sqrMagnitude <= r*r;
        }
    }
}
