// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;

namespace OpenKSP.Bundles
{
    // Invoked once during startup and only for files not already routed.
    // Work on immutable snapshots supplied by the bridge. No file is written
    // by the parser. Failed inputs are reported independently.
    public static class Importer
    {
        static bool Desktop(uint platform)
        {
            return platform == 2 || platform == 5 || platform == 6 || platform == 19 || platform == 24;
        }

        sealed class Description
        {
            public string Key;
            public uint Platform;
            public bool Portable;
        }

        static string Sibling(string request, Container target, IEnumerable<string> names,
            Func<string, byte[]> read, IDictionary<string, Description> catalog, Action<string> fail)
        {
            var linux = new List<string>();
            var other = new List<string>();
            string directory = Path.GetDirectoryName(request);
            foreach (string name in names)
            {
                if (request == name || Path.GetDirectoryName(name) != directory) continue;
                Description item;
                if (!catalog.TryGetValue(name, out item))
                {
                    try
                    {
                        using (var doc = new Container(read(name), name))
                            item = new Description { Key = doc.Identity, Platform = doc.Platform, Portable = doc.Portable };
                    }
                    catch (Exception e)
                    {
                        // An unrelated broken file must not prevent the search
                        // for another complete matching shader set.
                        item = null;
                        fail(name + ": " + e);
                    }
                    catalog[name] = item;
                }
                if (item == null || !item.Portable || item.Key != target.Identity) continue;
                if (item.Platform == 24) linux.Add(name);
                else if (item.Platform == 2) other.Add(name);
            }
            var choices = linux.Count == 0 ? other : linux;
            if (choices.Count != 1)
                throw new InvalidDataException("Expected one compatible GLCore sibling, found " + choices.Count);
            return choices[0];
        }

        public static void Build(string[] names, string[] pending, Func<string, byte[]> read,
                                 Action<string, string, byte[]> publish, Action<string> fail)
        {
            var catalog = new Dictionary<string, Description>(StringComparer.Ordinal);
            foreach (string name in pending)
            {
                Description item;
                if (catalog.TryGetValue(name, out item) && item == null) continue;
                try
                {
                    using (var doc = new Container(read(name), name))
                    {
                        catalog[name] = new Description { Key = doc.Identity, Platform = doc.Platform, Portable = doc.Portable };
                        if (doc.Platform == 13) continue;
                        if (!Desktop(doc.Platform)) throw new InvalidDataException("Unsupported platform " + doc.Platform);
                        string source = doc.Portable ? name : Sibling(name, doc, names, read, catalog, fail);
                        byte[] bytes;
                        using (var donor = source == name ? null : new Container(read(source), source))
                            bytes = doc.Convert(donor ?? doc);
                        doc.Verify(bytes, name);
                        publish(name, source, bytes);
                    }
                }
                catch (Exception e)
                {
                    if (!catalog.ContainsKey(name)) catalog[name] = null;
                    fail(name + ": " + e);
                }
            }
        }
    }
}
