// SPDX-License-Identifier: GPL-3.0-or-later
// Development builds only. No external-storage or GameData module discovery.
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using UnityEngine;

namespace OpenKSP.TouchLayer
{
    internal static class Host
    {
        const string Folder = "/data/user/0/org.openksp.monogame/files/openksp-live-v1/";
        const string Request = Folder + "request";
        const string Prefix = "OpenKSP.Live ";
        const int Budget = 16;
        static readonly string session = Guid.NewGuid().ToString("N");
        // Both normal startup and error recovery use the same controls build.
        static readonly ILiveV1 baseline = new OpenKSP.StartupControls.Entry();
        static readonly Dictionary<string, ILiveV1> loaded = new Dictionary<string, ILiveV1>();
        internal static ILiveV1 Active = baseline;
        static string current = "Controls", lastRequest = "-", result = "ready";
        static int count;
        static bool initialized;
        static float pollAt;
        static Exception failure;

        static void Report()
        {
            string state = session + " " + lastRequest + " " + result + " " + current + " " + count;
            Debug.Log(Prefix + state);
            try { File.WriteAllText(Folder + "state", state); }
            catch (Exception ex) { Debug.LogException(ex); }
        }

        static bool Hex(string text, int length)
        {
            if (text.Length != length) return false;
            foreach (char c in text)
                if (!(c >= '0' && c <= '9') && !(c >= 'a' && c <= 'f')) return false;
            return true;
        }

        static Type ControlsEntry(Assembly library, string name)
        {
            if (library.GetName().Name != name) throw new InvalidDataException("Assembly identity mismatch");
            Type entry = library.GetType(name + ".Entry", true);
            Type hooks = library.GetType(name + ".Hooks", true);
            var draw = hooks.GetMethod("DrawPad", BindingFlags.NonPublic | BindingFlags.Static,
                                       null, Type.EmptyTypes, null);
            if (!typeof(ILiveV1).IsAssignableFrom(entry) || draw == null || draw.ReturnType != typeof(void))
                throw new InvalidDataException("Candidate is missing touch controls");
            foreach (string asset in new[] { "touch.png", "stick.png" })
                using (Stream data = library.GetManifestResourceStream(asset))
                    if (data == null || data.Length == 0) throw new InvalidDataException("Missing " + asset);
            return entry;
        }

        static ILiveV1 Resolve(string tag, string digest)
        {
            if (!Hex(tag, 32) || !Hex(digest, 64)) throw new InvalidDataException("Invalid payload description");
            string path = Folder + "candidate";
            var file = new FileInfo(path);
            if (file.Length < 512 || file.Length > 4 * 1024 * 1024)
                throw new InvalidDataException("Unexpected payload size");
            byte[] bytes = File.ReadAllBytes(path);
            using (var sha = SHA256.Create())
                if (BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-", "").ToLowerInvariant() != digest)
                    throw new InvalidDataException("Payload checksum mismatch");
            string name = "OpenKSP.Live_" + tag;
            ILiveV1 cached;
            if (loaded.TryGetValue(digest, out cached))
            {
                if (cached.GetType().FullName != name + ".Entry")
                    throw new InvalidDataException("Cached identity mismatch");
                return cached;
            }
            if (count >= Budget) throw new InvalidOperationException("Restart before loading more revisions");
            count++;
            var entry = ControlsEntry(Assembly.Load(bytes), name);
            var next = (ILiveV1)Activator.CreateInstance(entry);
            if (!next.Idle) throw new InvalidDataException("New input implementation is busy");
            loaded.Add(digest, next);
            return next;
        }

        static void Poll()
        {
            if (!initialized)
            {
                Directory.CreateDirectory(Folder);
                initialized = true;
                Report();
            }
            if (!File.Exists(Request) || Input.touchCount != 0) return;
            try { if (!Active.Idle) return; }
            catch (Exception ex)
            {
                // The request is still pending. Retry it against built-in input.
                Fallback(ex, true);
                return;
            }
            var watch = System.Diagnostics.Stopwatch.StartNew();
            string[] parts = File.ReadAllText(Request).Trim().Split(' ');
            lastRequest = parts.Length == 4 && Hex(parts[1], 32) ? parts[1] : "-";
            result = "rejected";
            try
            {
                if (lastRequest == "-" || parts[0] != session)
                    throw new InvalidDataException("Stale or malformed request");
                var next = Resolve(parts[2], parts[3]);
                if (next != Active)
                {
                    if (!ReleaseActive()) return;
                    Active = next;
                    current = parts[2];
                }
                result = "switched";
                Debug.Log(Prefix + "switch ms=" + watch.Elapsed.TotalMilliseconds + " frame=" + Time.frameCount);
            }
            finally
            {
                File.Delete(Request);
                if (result == "rejected") Report();
            }
        }

        // A failed input read returns its physical sample immediately. Defer
        // Unity object cleanup to the main thread, including for fixed ticks.
        internal static void Fault(Exception ex)
        {
            System.Threading.Interlocked.CompareExchange(ref failure, ex, null);
        }

        static void Recover()
        {
            var error = System.Threading.Interlocked.Exchange(ref failure, null);
            if (error != null) Fallback(error, true);
        }

        static bool ReleaseActive()
        {
            try { Active.Stop(); return true; }
            catch (Exception ex)
            {
                // Stop may already have disposed resources. Never repeat it.
                Fallback(ex, false);
                return false;
            }
        }

        static void Fallback(Exception error, bool cleanup)
        {
            Debug.LogException(error);
            ILiveV1 failed = Active;
            Active = baseline;
            current = "Controls";
            if (cleanup)
            {
                try { failed.Stop(); }
                catch (Exception ex) { Debug.LogException(ex); }
            }
            result = "fallback";
            Report();
        }

        internal static void Update()
        {
            Recover();
            bool changed = false;
            if (Time.realtimeSinceStartup >= pollAt)
            {
                pollAt = Time.realtimeSinceStartup + .25f;
                string old = lastRequest;
                try { Poll(); }
                catch (Exception e) { Debug.LogWarning(Prefix + "request error " + e); }
                changed = old != lastRequest && result == "switched";
            }
            try { Active.Update(); }
            catch (Exception e) { Fault(e); }
            if (failure != null) Recover();
            else if (changed) Report();
        }
    }
}
