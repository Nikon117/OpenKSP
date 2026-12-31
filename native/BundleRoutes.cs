// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using UnityEngine;

namespace OpenKSP
{
    // The native AssetBundle bridge consults this table on each local load.
    // Extend the APK's table once before the loading scene starts.
    internal static class BundleRoutes
    {
        const string Key = "OPENKSP_BUNDLES";
        [DllImport("libc.so", EntryPoint="setenv", SetLastError=true)]
        static extern int SetEnv(string key, string value, int overwrite);

        static string PathInGame(string root, string relative)
        {
            if (!relative.StartsWith("GameData/", StringComparison.Ordinal) ||
                relative.IndexOfAny(new[] { '\\', ':', '\r', '\n', '\t', '\0' }) >= 0)
                throw new InvalidDataException("Invalid GameData path");
            foreach (string part in relative.Split('/'))
                if (part == "" || part == "." || part == "..")
                    throw new InvalidDataException("Invalid GameData component");
            return Path.Combine(root, relative);
        }

        internal static bool Matches(string path, string hash)
        {
            if (hash.Length != 64 || !File.Exists(path)) return false;
            using (var stream = File.OpenRead(path))
            using (var sha = SHA256.Create())
                return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") == hash;
        }

        internal static string Extend(string root, string cache, string original, IEnumerable<string> rows,
                                      Action<string> log)
        {
            var routes = new List<string>();
            var used = new HashSet<string>(StringComparer.Ordinal);
            foreach (var row in original.Split('\n'))
            {
                if (row.Length == 0) continue;
                used.Add(row.Split('\t')[0]);
                routes.Add(row);
            }
            foreach (var row in rows)
            {
                try
                {
                    string[] f = row.Split('\t');
                    if (f.Length != 5 || f[4].Length != 64 || !Array.TrueForAll(f[4].ToCharArray(), Uri.IsHexDigit))
                        throw new InvalidDataException("Invalid cached bundle record");
                    string request = PathInGame(root, f[0]), donor = PathInGame(root, f[2]);
                    if (used.Contains(request) || !File.Exists(request)) continue;
                    string target = Path.Combine(cache, f[4] + ".bundle");
                    if (!Matches(request, f[1]) ||
                        (request == donor ? f[1] != f[3] : !Matches(donor, f[3])) || !Matches(target, f[4]))
                        throw new InvalidDataException("Changed source or cache for " + f[0]);
                    routes.Add(request + "\t" + target);
                    used.Add(request);
                    log("verified " + f[0] + " -> " + f[4]);
                }
                catch (Exception e) { log("rejected " + e.Message); }
            }
            return routes.Count == 0 ? "" : String.Join("\n", routes.ToArray()) + "\n";
        }

        internal static void Begin(string root)
        {
            try
            {
                string cache = Path.Combine(Application.persistentDataPath, "AndroidBundles");
                string index = Path.Combine(cache, "routes.tsv");
                string before = Environment.GetEnvironmentVariable(Key) ?? "";
                string after = before;
                Action<string> log = message => Debug.Log("OpenKSP.Bundles " + message);
                if (File.Exists(index))
                {
                    try { after = Extend(root, cache, after, File.ReadLines(index), log); }
                    catch (Exception e) { Debug.LogException(e); }
                }
#if OPENKSP_BUNDLE_IMPORT
                try
                {
                    var rows = BundleDiscovery.Automatic(root, cache, after, log,
                        message => Debug.LogWarning("OpenKSP.Bundles " + message));
                    after = Extend(root, cache, after, rows, log);
                }
                catch (Exception e) { Debug.LogException(e); }
#endif
                if (after != before && SetEnv(Key, after, 1) != 0)
                    throw new IOException("Cannot publish bundle table " + Marshal.GetLastWin32Error());
                BundleInputs.Register(root, cache, after, log,
                    message => Debug.LogWarning("OpenKSP.Bundles " + message));
            }
            catch (Exception e) { Debug.LogException(e); }
        }
    }
}
