// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace OpenKSP
{
    // Local, read-only inspection of GameData. Only the output cache is writable.
    // Group siblings by directory: changing one package neither invalidates other
    // packages nor permits a shader with the same name in a different mod.
    internal sealed class BundleDiscovery
    {
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);
        static readonly char[] Reserved = { '\\', ':', '\t', '\r', '\n', '\0' };
        static readonly object Gate = new object();
        static MethodInfo importer;
        readonly string root, cache;
        readonly Action<string> log, error;
        readonly HashSet<string> routed = new HashSet<string>(StringComparer.Ordinal);
        readonly List<string> result = new List<string>();
        int scanned, found, generated, hits;

        BundleDiscovery(string root, string cache, string before, Action<string> log, Action<string> error)
        {
            this.root = root;
            this.cache = cache;
            this.log = log;
            this.error = error;
            foreach (string line in before.Split('\n'))
                if (line.Length != 0) routed.Add(line.Split('\t')[0]);
        }

        static string Digest(byte[] bytes)
        {
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
        }

        static Assembly Embedded(string name)
        {
            using (var data = typeof(BundleDiscovery).Assembly.GetManifestResourceStream(name + ".dll"))
            {
                if (data == null) throw new FileNotFoundException("Missing embedded reader", name);
                using (var reader = new BinaryReader(data))
                {
                    byte[] bytes = reader.ReadBytes(checked((int)data.Length));
                    if (bytes.Length != data.Length) throw new EndOfStreamException(name);
                    Assembly assembly = Assembly.Load(bytes);
                    if (assembly.GetName().Name != name) throw new InvalidDataException("Invalid reader " + name);
                    return assembly;
                }
            }
        }

        static MethodInfo Reader()
        {
            lock (Gate)
            {
                if (importer == null)
                {
                    Embedded("AssetsTools.NET");
                    importer = Embedded("OpenKSP.BundleImport").GetType("OpenKSP.Bundles.Importer", true)
                                                              .GetMethod("Build", BindingFlags.Static | BindingFlags.Public);
                    if (importer == null) throw new MissingMethodException("No bundle reader");
                }
                return importer;
            }
        }

        // A file is complete before its name is published. Only generated
        // files named by their digest may be replaced, never an input.
        static void Store(string path, byte[] data)
        {
            if (File.Exists(path) && BundleRoutes.Matches(path, Digest(data))) return;
            string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write))
                    output.Write(data, 0, data.Length);
                if (File.Exists(path))
                {
                    string saved = temp + ".previous";
                    File.Move(path, saved);
                    try { File.Move(temp, path); }
                    catch
                    {
                        if (!File.Exists(path)) File.Move(saved, path);
                        throw;
                    }
                    File.Delete(saved);
                }
                else File.Move(temp, path);
            }
            finally { if (File.Exists(temp)) File.Delete(temp); }
        }

        static bool Magic(byte[] b)
        {
            return b[0]=='U' && b[1]=='n' && b[2]=='i' && b[3]=='t' && b[4]=='y' &&
                   ((b[5]=='F' && b[6]=='S' && b[7]==0) ||
                    (b[8]==0 && ((b[5]=='W' && b[6]=='e' && b[7]=='b') ||
                                 (b[5]=='R' && b[6]=='a' && b[7]=='w'))));
        }

        // Verify the complete index, including any native Android entries that
        // intentionally require no route. A damaged copy triggers a fresh read.
        string[] Cached(string index, string key, Dictionary<string,string> hashes, List<string> pending)
        {
            string text = File.ReadAllText(index, Utf8);
            int nl = text.IndexOf('\n');
            if (nl < 0 || text.Substring(0, nl) != Digest(Utf8.GetBytes(key + "\n" + text.Substring(nl+1))))
                throw new InvalidDataException("Invalid generated index digest");
            var rows = new List<string>();
            var unseen = new HashSet<string>(pending, StringComparer.Ordinal);
            foreach (string row in text.Substring(nl+1).Split('\n'))
            {
                if (row.Length == 0) continue;
                string[] f = row.Split('\t');
                if ((f.Length != 2 && f.Length != 5) || !unseen.Remove(f[0]) || hashes[f[0]] != f[1])
                    throw new InvalidDataException("Invalid generated input");
                if (f.Length == 2) continue;
                if (!hashes.ContainsKey(f[2]) || hashes[f[2]] != f[3] || f[4].Length != 64 ||
                    !Array.TrueForAll(f[4].ToCharArray(), Uri.IsHexDigit) ||
                    !BundleRoutes.Matches(Path.Combine(cache, f[4] + ".bundle"), f[4]))
                    throw new InvalidDataException("Regenerating " + f[0]);
                rows.Add(row);
            }
            if (unseen.Count != 0) throw new InvalidDataException("Incomplete generated index");
            return rows.ToArray();
        }

        void ConvertGroup(List<string> names)
        {
            names.Sort(StringComparer.Ordinal);
            if (names.TrueForAll(n => routed.Contains(Path.Combine(root, n)))) return;
            var signature = new StringBuilder();
            signature.Append(typeof(BundleDiscovery).Module.ModuleVersionId).Append('\n');
            var hashes = new Dictionary<string,string>(StringComparer.Ordinal);
            var pending = new List<string>();
            foreach (string name in names)
            {
                try
                {
                    string path = Path.Combine(root, name);
                    using (var stream = File.OpenRead(path))
                    using (var sha = SHA256.Create())
                        hashes[name] = BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
                    bool used = routed.Contains(path);
                    if (!used) pending.Add(name);
                    signature.Append(used ? "+" : "-").Append(name).Append('\t').Append(hashes[name]).Append('\n');
                }
                catch (Exception e) { error(name + " " + e); }
            }
            if (pending.Count == 0) return;
            Directory.CreateDirectory(cache);
            string key = Digest(Utf8.GetBytes(signature.ToString()));
            string index = Path.Combine(cache, "auto-" + key + ".tsv");
            if (File.Exists(index))
            {
                try
                {
                    string[] rows = Cached(index, key, hashes, pending);
                    result.AddRange(rows);
                    hits += rows.Length;
                    return;
                }
                catch (Exception e) { error(index + " " + e.Message); }
            }

            bool complete = true;
            var records = new StringBuilder();
            var unseen = new HashSet<string>(pending, StringComparer.Ordinal);
            Func<string,byte[]> read = name => {
                byte[] bytes = File.ReadAllBytes(Path.Combine(root, name));
                if (Digest(bytes) != hashes[name]) throw new IOException("Bundle changed during import " + name);
                return bytes;
            };
            Action<string,string,byte[]> publish = (name, source, data) => {
                string hash = Digest(data);
                string row = String.Join("\t", new[] { name, hashes[name], source, hashes[source], hash });
                if (!unseen.Remove(name)) throw new InvalidDataException("Duplicate bundle " + name);
                Store(Path.Combine(cache, hash + ".bundle"), data);
                records.Append(row).Append('\n');
                result.Add(row);
                ++generated;
                log("generated " + name + " from " + source + " -> " + hash);
            };
            Action<string> reject = message => { complete = false; error("import " + message); };
            Reader().Invoke(null, new object[] { names.FindAll(hashes.ContainsKey).ToArray(),
                                                pending.ToArray(), read, publish, reject });
            if (complete)
            {
                foreach (string name in pending)
                    if (unseen.Contains(name)) records.Append(name).Append('\t').Append(hashes[name]).Append('\n');
                string body = records.ToString();
                Store(index, Utf8.GetBytes(Digest(Utf8.GetBytes(key + "\n" + body)) + "\n" + body));
            }
        }

        void Visit(DirectoryInfo directory, string relative)
        {
            var names = new List<string>();
            var bytes = new byte[9];
            foreach (var entry in directory.GetFileSystemInfos())
            {
                string name = relative + "/" + entry.Name;
                try
                {
                    // The base game has its own platform asset pipeline.
                    if (name == "GameData/Squad" || (entry.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    if (entry.Name.IndexOfAny(Reserved) >= 0) throw new InvalidDataException("Invalid bundle path");
                    var subdir = entry as DirectoryInfo;
                    if (subdir != null) { Visit(subdir, name); continue; }
                    ++scanned;
                    using (var stream = new FileStream(entry.FullName, FileMode.Open, FileAccess.Read, FileShare.Read, 16))
                    {
                        int count = 0, got;
                        while (count < bytes.Length && (got = stream.Read(bytes, count, bytes.Length-count)) > 0)
                            count += got;
                        if (count == bytes.Length && Magic(bytes)) { names.Add(name); ++found; }
                    }
                }
                catch (Exception e) { error(name + " " + e); }
            }
            if (names.Count > 0) ConvertGroup(names);
        }

        internal static IEnumerable<string> Automatic(string root, string cache, string before,
                                                      Action<string> log, Action<string> error)
        {
            var scan = new BundleDiscovery(root, cache, before, log, error);
            var start = System.Diagnostics.Stopwatch.StartNew();
            var data = new DirectoryInfo(Path.Combine(root, "GameData"));
            if (data.Exists && (data.Attributes & FileAttributes.ReparsePoint) == 0)
            {
                try { scan.Visit(data, "GameData"); }
                catch (Exception e) { error("GameData " + e); }
            }
            log("scanned=" + scan.scanned + " bundles=" + scan.found + " generated=" + scan.generated +
                " reused=" + scan.hits + " ms=" + start.ElapsedMilliseconds);
            return scan.result;
        }
    }
}
