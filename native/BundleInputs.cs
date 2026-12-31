// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;

namespace OpenKSP
{
    // Some plug-ins read a desktop bundle themselves before handing it to
    // Unity. Index only sources for which a verified local Android file was
    // already published. No file name, extension or mod identity is assumed.
    internal sealed class BundleInputs
    {
        sealed class Entry
        {
            internal string Source, Target, Digest;
        }

        static volatile BundleInputs current;
        readonly Dictionary<long, Dictionary<string, Entry>> sizes =
            new Dictionary<long, Dictionary<string, Entry>>();
        readonly Action<string> note, warn;

        BundleInputs(Action<string> note, Action<string> warn)
        {
            this.note = note;
            this.warn = warn;
        }

        static string Digest(Stream input)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "");
        }

        static string Prefix(string folder)
        {
            return Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        }

        internal static void Register(string root, string cache, string table, Action<string> note, Action<string> warn)
        {
            var next = new BundleInputs(note, warn);
            string game = Prefix(Path.Combine(root, "GameData"));
            string output = Prefix(cache);
            foreach (string row in table.Split('\n'))
            {
                if (row.Length == 0) continue;
                try
                {
                    string[] fields = row.Split('\t');
                    if (fields.Length != 2) throw new InvalidDataException("Invalid bundle input row");
                    string source = Path.GetFullPath(fields[0]), target = Path.GetFullPath(fields[1]);
                    string sha = Path.GetFileNameWithoutExtension(target);
                    if (!source.StartsWith(game, StringComparison.Ordinal) || target != output + sha + ".bundle" ||
                        sha.Length != 64 || !Array.TrueForAll(sha.ToCharArray(), Uri.IsHexDigit))
                        throw new InvalidDataException("Invalid bundle input path");
                    string identity;
                    long size;
                    using (var file = File.OpenRead(source))
                    {
                        size = file.Length;
                        if (size == 0) throw new InvalidDataException("Empty bundle input " + source);
                        identity = Digest(file);
                    }
                    Dictionary<string, Entry> entries;
                    if (!next.sizes.TryGetValue(size, out entries))
                        next.sizes.Add(size, entries = new Dictionary<string, Entry>(StringComparer.Ordinal));
                    Entry prior;
                    if (!entries.TryGetValue(identity, out prior))
                        entries.Add(identity, new Entry { Source = source, Target = target, Digest = sha.ToUpperInvariant() });
                    else if (prior != null && prior.Target != target)
                    {
                        // The caller supplied no directory. Picking one of two
                        // different conversions would depend on enumeration order.
                        entries[identity] = null;
                        warn("ambiguous bundle bytes: " + source + " and " + prior.Source);
                    }
                }
                catch (Exception e) { warn("input index " + e); }
            }
            current = next;
        }

        byte[] Resolve(Stream input)
        {
            if (!input.CanRead || !input.CanSeek || input.Position != 0) return null;
            Dictionary<string, Entry> entries;
            if (!sizes.TryGetValue(input.Length, out entries)) return null;

            string identity;
            try { identity = Digest(input); }
            finally { input.Position = 0; }
            Entry entry;
            if (!entries.TryGetValue(identity, out entry) || entry == null) return null;
            byte[] result = File.ReadAllBytes(entry.Target);
            using (var file = new MemoryStream(result, false))
                if (Digest(file) != entry.Digest)
                    throw new InvalidDataException("Changed Android bundle " + entry.Target);
            note("verified buffer " + entry.Source + " -> " + entry.Digest);
            return result;
        }

        // Called by the native player bridge. Independent results are important:
        // Unity may retain streams and read them from worker threads until unload.
        internal static byte[] Bytes(byte[] source)
        {
            BundleInputs registry = current;
            if (registry == null || source == null || !registry.sizes.ContainsKey(source.LongLength)) return source;
            try
            {
                using (var input = new MemoryStream(source, false))
                    return registry.Resolve(input) ?? source;
            }
            catch (Exception e) { registry.warn("byte input " + e); return source; }
        }

        internal static Stream Reader(Stream source)
        {
            BundleInputs registry = current;
            if (registry == null || source == null ||
                (source.GetType() != typeof(MemoryStream) && source.GetType() != typeof(FileStream))) return source;
            try
            {
                byte[] bytes = registry.Resolve(source);
                return bytes == null ? source : new MemoryStream(bytes, false);
            }
            catch (Exception e) { registry.warn("stream input " + e); return source; }
        }
    }
}
