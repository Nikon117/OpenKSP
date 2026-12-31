// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;

namespace OpenKSP
{
    // UrlDir visits files before subdirectories. Keep those two lists separate
    // and leave every FileSystemInfo, including the spelling of its path, intact.
    // Discovery order matters to successive GameDatabase patches.
    public static class DesktopOrder
    {
        static int Compare(FileSystemInfo a, FileSystemInfo b)
        {
            int primary = String.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
            return primary != 0 ? primary : String.CompareOrdinal(a.Name, b.Name);
        }

        public static FileInfo[] Files(FileInfo[] entries)
        {
            if (entries.Length > 1) Array.Sort<FileInfo>(entries, Compare);
            return entries;
        }

        public static DirectoryInfo[] Directories(DirectoryInfo[] entries)
        {
            if (entries.Length > 1) Array.Sort<DirectoryInfo>(entries, Compare);
            return entries;
        }
    }
}
