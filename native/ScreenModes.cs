// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace OpenKSP
{
    // Snapshot the initial full player surface before KSP requests a desktop
    // backbuffer. The safe area is for positioning controls, not the camera.
    public static class ScreenModes
    {
        const string Preference = "OpenKSP.Display.Native.v1";
        static int nativeW, nativeH, previousW, previousH;
        static Resolution[] available;
        static bool migrate;

        internal static Resolution[] Build(int w, int h)
        {
            if (w <= 0 || h <= 0) throw new ArgumentOutOfRangeException();
            var modes = new List<Resolution>();
            // Respect the desktop UI's 960x720 minimum when hardware allows it.
            int minH = Math.Max(720, (int)Math.Ceiling(960.0 * h / w));
            int a = w, b = h;
            while (b != 0) { int t = a % b; a = b; b = t; }
            // Snap to the exact reduced ratio if there are enough integer sizes.
            // Otherwise round the long edge once to the closest physical pixel.
            int quantum = a >= 8 ? h / a : 1;
            int last = 0;
            foreach (int percent in new[] { 0, 50, 60, 70, 75, 80, 90, 100 })
            {
                int y = Math.Max((int)Math.Ceiling((double)minH / quantum),
                    (int)Math.Round(h * (double)percent / (100 * quantum))) * quantum;
                y = Math.Min(h, y);
                if (y == last) continue;
                int x = (int)Math.Round((double)y * w / h);
                if (y < h && (x < 960 || y < 720 || h - y < 16)) continue;
                if (y < h && last > 0 && y - last < 16) continue;
                modes.Add(new Resolution { width = x, height = y });
                last = y;
            }
            return modes.ToArray();
        }

        public static void Begin()
        {
            if (available != null) return;
            nativeW = previousW = Screen.width;
            nativeH = previousH = Screen.height;
            if (nativeW <= 0 || nativeH <= 0) return;
            available = Build(nativeW, nativeH);
            string key = nativeW + "x" + nativeH;
            migrate = PlayerPrefs.GetString(Preference, "") != key;
            var list = new List<string>();
            foreach (var r in available) list.Add(r.width + "x" + r.height);
            Debug.Log("OpenKSP.Display surface=" + key + " modes=" + String.Join(",", list.ToArray()));
        }

        public static Resolution[] Options()
        {
            Begin();
            return available ?? Screen.resolutions;
        }

        public static void Defaults(ref int w, ref int h)
        {
            Begin();
            if (available == null) return;
            w = nativeW;
            h = nativeH;
        }

        public static void Restore(ref int w, ref int h)
        {
            Begin();
            if (available == null) return;
            if (migrate)
            {
                migrate = false;
                PlayerPrefs.SetString(Preference, nativeW + "x" + nativeH);
                PlayerPrefs.Save();
            }
            else
                foreach (var r in available)
                    if (w == r.width && h == r.height) return;
            Defaults(ref w, ref h);
        }

        public static void Apply(int w, int h, bool fullscreen)
        {
            Restore(ref w, ref h);
            Debug.Log("OpenKSP.Display request=" + w + "x" + h + " fullscreen=" + fullscreen);
            Screen.SetResolution(w, h, fullscreen);
        }

        // Unity applies resolution changes at frame end. Request the saved
        // backbuffer before the loading scene creates any plug-in windows.
        // GameSettings still owns the file and applies the final settings.
        internal static bool TryStartupMode(IEnumerable<string> lines, Resolution[] modes, out int w, out int h)
        {
            w = h = 0;
            foreach (var line in lines)
            {
                int at = line.IndexOf('=');
                if (at < 0) continue;
                var key = line.Substring(0, at).Trim();
                if (key == "SCREEN_RESOLUTION_WIDTH") int.TryParse(line.Substring(at + 1), out w);
                if (key == "SCREEN_RESOLUTION_HEIGHT") int.TryParse(line.Substring(at + 1), out h);
            }
            foreach (var r in modes)
                if (r.width == w && r.height == h) return true;
            return false;
        }

        internal static void Prime(string root)
        {
            if (available == null || migrate) return;
            var path = Path.Combine(root, "settings.cfg");
            if (!File.Exists(path)) return;
            try
            {
                int w, h;
                if (TryStartupMode(File.ReadLines(path), available, out w, out h) &&
                    (w != nativeW || h != nativeH)) Apply(w, h, true);
            }
            catch (IOException e) { Debug.LogWarning("OpenKSP.Display " + e.Message); }
            catch (UnauthorizedAccessException e) { Debug.LogWarning("OpenKSP.Display " + e.Message); }
        }

        public static void Observe()
        {
            int w = Screen.width, h = Screen.height;
            if (w <= 0 || h <= 0 || (w == previousW && h == previousH)) return;
            Debug.Log("OpenKSP.Display resized=" + w + "x" + h + " previous=" + previousW + "x" + previousH);
            previousW = w;
            previousH = h;
        }
    }
}
