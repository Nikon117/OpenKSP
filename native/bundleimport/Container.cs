// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using AssetsTools.NET;
using AssetsTools.NET.Extra;
using Field = AssetsTools.NET.AssetTypeValueField;

namespace OpenKSP.Bundles
{
    internal sealed class Container : IDisposable
    {
        const int Shader = 48;
        readonly AssetsManager manager = new AssetsManager();
        readonly Dictionary<long, Field> shaders = new Dictionary<long, Field>();
        AssetsFileInstance file;
        BundleFileInstance bundle;
        LegacyBundle legacy;
        string cab;
        int index;

        public uint Platform { get; private set; }
        public string Identity { get; private set; }
        public bool Portable { get; private set; }
        public string Name { get { return cab; } }

        public Container(byte[] bytes, string path)
        {
            try
            {
                if (!BitConverter.IsLittleEndian) throw new NotSupportedException("Requires a little-endian player");
                if (bytes[5] == (byte)'F')
                {
                    bundle = manager.LoadBundleFile(new MemoryStream(bytes, false), path, true);
                    var directory = bundle.file.BlockAndDirInfo.DirectoryInfos;
                    if (bundle.file.Header.Signature != "UnityFS" || directory.Count == 0 ||
                        directory.Select(d => d.Name).Distinct(StringComparer.Ordinal).Count() != directory.Count)
                        throw new InvalidDataException("Invalid UnityFS directory");
                    // Streaming resources can precede or follow the serialized
                    // asset. Never reinterpret or repack their object offsets.
                    if (directory.Count > 1)
                    {
                        index = directory.FindIndex(d => d.IsSerialized);
                        if (index < 0 || directory.Any(d => (d.Flags & 3) != 0) ||
                            directory.Count(d => d.IsSerialized) != 1)
                            throw new InvalidDataException("Expected one serialized file and raw resource streams");
                    }
                    if (!bundle.file.IsAssetsFile(index))
                        throw new InvalidDataException("Expected one UnityFS serialized file");
                    cab = bundle.file.GetFileName(index);
                    file = manager.LoadAssetsFileFromBundle(bundle, index, false);
                }
                else
                {
                    legacy = new LegacyBundle(bytes);
                    cab = legacy.Name;
                    file = new AssetsFileInstance(new MemoryStream(legacy.Data, legacy.FileOffset,
                        legacy.FileSize, false), path);
                }
                if (file == null) throw new InvalidDataException("Missing serialized file");
                var header = file.file.Header;
                var meta = file.file.Metadata;
                uint version = header.Version;
                if (header.Endianness || !meta.TypeTreeEnabled ||
                    (legacy != null ? version != 15 : version != 17 && version != 20 && version != 21))
                    throw new InvalidDataException("Unsupported serialization format " + version);
                Platform = meta.TargetPlatform;
                Portable = true;
                // Compare object identities, never guesses based on filenames.
                var key = new StringBuilder();
                key.Append(version).Append(':').Append(meta.UnityVersion);
                foreach (var info in meta.AssetInfos.OrderBy(a => a.PathId))
                {
                    key.Append('|').Append(info.PathId).Append(':').Append(info.TypeId);
                    if (info.TypeId != Shader) continue;
                    var shader = manager.GetBaseField(file, info);
                    var label = shader["m_ParsedForm"]["m_Name"].AsString;
                    key.Append(':').Append(label.Length).Append(':').Append(label);
                    if (!ShaderData.Portable(shader)) Portable = false;
                    shaders.Add(info.PathId, shader);
                }
                Identity = key.ToString();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        static void Target(byte[] raw, int start, uint before)
        {
            // Header versions 15 through 21 store the platform immediately
            // after the nul-terminated Unity version at byte 20.
            int p = Array.IndexOf(raw, (byte)0, start+20)+1;
            if (p == 0 || p > raw.Length-5 || raw[start+16] != 0 ||
                BitConverter.ToUInt32(raw, p) != before || raw[p+4] == 0)
                throw new InvalidDataException("Invalid serialized asset header");
            Buffer.BlockCopy(BitConverter.GetBytes(13), 0, raw, p, 4);
        }

        public byte[] Convert(Container source)
        {
            if (Identity != source.Identity || !source.Portable)
                throw new InvalidDataException("Incompatible shader source");
            if (legacy != null)
            {
                if (shaders.Count != 0) throw new InvalidDataException("Unsupported streamed shader");
                Target(legacy.Data, legacy.FileOffset, Platform);
                return legacy.Save();
            }

            var assets = file.file;
            var directory = bundle.file.BlockAndDirInfo.DirectoryInfos[index];
            if (shaders.Count == 0)
            {
                // Fonts, textures and documents need no reserialization.
                bundle.file.GetFileRange(index, out long offset, out long length);
                var reader = bundle.file.DataReader;
                reader.Position = offset;
                byte[] raw = reader.ReadBytes(checked((int)length));
                if (raw.Length != length) throw new EndOfStreamException();
                Target(raw, 0, Platform);
                directory.SetNewData(raw);
            }
            else
            {
                foreach (var info in assets.Metadata.AssetInfos)
                {
                    if (info.TypeId != Shader) continue;
                    var shader = source.shaders[info.PathId];
                    ShaderData.Convert(shader);
                    info.SetNewData(shader);
                }
                assets.Metadata.TargetPlatform = 13;
                directory.SetNewData(assets);
            }
            using (var data = new MemoryStream())
            {
                bundle.file.Write(new AssetsFileWriter(data));
                return data.ToArray();
            }
        }

        static void SameBytes(AssetsFileReader a, long start, AssetsFileReader b, long other, long length)
        {
            a.Position = start;
            b.Position = other;
            while (length > 0)
            {
                int n = (int)Math.Min(65536, length);
                byte[] left = a.ReadBytes(n), right = b.ReadBytes(n);
                if (left.Length != n || right.Length != n) throw new EndOfStreamException();
                for (int i = 0; i < n; ++i)
                    if (left[i] != right[i]) throw new InvalidDataException("Unexpected change in unconverted data");
                length -= n;
            }
        }

        void VerifyPayload(Container other)
        {
            if (bundle != null)
            {
                var before = bundle.file.BlockAndDirInfo.DirectoryInfos;
                var after = other.bundle.file.BlockAndDirInfo.DirectoryInfos;
                if (index != other.index || before.Count != after.Count)
                    throw new InvalidDataException("Changed UnityFS directory");
                for (int i = 0; i < before.Count; ++i)
                {
                    if (before[i].Name != after[i].Name || before[i].Flags != after[i].Flags)
                        throw new InvalidDataException("Changed UnityFS member");
                    if (i == index) continue;
                    bundle.file.GetFileRange(i, out long offset, out long length);
                    other.bundle.file.GetFileRange(i, out long otherOffset, out long otherLength);
                    if (length != otherLength) throw new InvalidDataException("Changed resource length");
                    SameBytes(bundle.file.DataReader, offset, other.bundle.file.DataReader, otherOffset, length);
                }
            }
            var old = file.file;
            var saved = other.file.file;
            var byId = saved.Metadata.AssetInfos.ToDictionary(a => a.PathId);
            foreach (var info in old.Metadata.AssetInfos)
            {
                if (info.TypeId == Shader) continue;
                var copy = byId[info.PathId];
                if (info.ByteSize != copy.ByteSize) throw new InvalidDataException("Changed object length");
                SameBytes(old.Reader, info.GetAbsoluteByteOffset(old), saved.Reader, copy.GetAbsoluteByteOffset(saved),
                          info.ByteSize);
            }
        }

        public void Verify(byte[] bytes, string path)
        {
            using (var other = new Container(bytes, path))
            {
                if (other.Platform != 13 || other.Identity != Identity || other.cab != cab ||
                    !file.file.Metadata.Externals.Select(e => e.PathName).SequenceEqual(
                        other.file.file.Metadata.Externals.Select(e => e.PathName)))
                    throw new InvalidDataException("Converted bundle identity changed");
                VerifyPayload(other);
                foreach (var shader in other.shaders.Values)
                    if (shader["platforms"][0].Children.Count != 1 || shader["platforms"][0][0].AsUInt != 9)
                        throw new InvalidDataException("Expected a single GLES shader platform");
            }
        }

        public void Dispose()
        {
            if (legacy != null && file != null) file.file.Close();
            manager.UnloadAll(true);
        }
    }
}
