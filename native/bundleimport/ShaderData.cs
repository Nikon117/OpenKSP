// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using AssetsTools.NET;
using LZ4ps;
using Field = AssetsTools.NET.AssetTypeValueField;

namespace OpenKSP.Bundles
{
    // Unity 2018.4 / 2019 desktop player programs. Preserve variant indices,
    // keyword lists, constant buffers and bindings. Only change the GL dialect.
    internal static class ShaderData
    {
        const int GlCore = 15, Gles = 9;
        static readonly Regex Version = new Regex(@"^#version (150|330|420)\s*$", RegexOptions.Multiline);
        static readonly Regex Extension = new Regex(
            @"^#extension GL_ARB_(explicit_attrib_location|shader_bit_encoding|shading_language_420pack|shader_storage_buffer_object) : (?:require|enable)\s*$",
            RegexOptions.Multiline);
        const string Header = "#version 310 es\nprecision highp float;\nprecision highp int;\n" +
            "precision highp sampler2D;\nprecision highp samplerCube;\nprecision highp sampler3D;\n" +
            "precision highp sampler2DShadow;\nprecision highp samplerCubeShadow;\n" +
            "precision highp sampler2DArray;\nprecision highp sampler2DArrayShadow;\n";
        static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        static bool IsGL(int type)
        {
            return type == 6 || type == 7 || type == 8;
        }

        public static bool Portable(Field shader)
        {
            return shader["platforms"][0].Children.Any(p => p.AsUInt == GlCore);
        }

        static int Number(byte[] data, int offset)
        {
            if (offset < 0 || offset > data.Length-4) throw new InvalidDataException("Truncated shader");
            int n = BitConverter.ToInt32(data, offset);
            if (n < 0) throw new InvalidDataException("Invalid shader integer");
            return n;
        }

        static void Store(byte[] data, int offset, int value)
        {
            Buffer.BlockCopy(BitConverter.GetBytes(value), 0, data, offset, 4);
        }

        static int Align(int length)
        {
            return checked(length+3) & ~3;
        }

        static byte[] Translate(byte[] program)
        {
            int version = Number(program, 0);
            int groups = version == 201802150 ? 1 : version == 201806140 ? 2 : 0;
            if (groups == 0 || !IsGL(Number(program, 4)))
                throw new InvalidDataException("Unsupported shader program");
            int pos = 24;
            for (int g = 0; g < groups; ++g)
            {
                int count = Number(program, pos);
                pos += 4;
                for (int i=0; i<count; ++i)
                    pos = Align(checked(pos + 4 + Number(program, pos)));
            }
            int size = Number(program, pos);
            int suffix = Align(checked(pos + 4 + size));
            if (suffix > program.Length) throw new InvalidDataException("Shader bounds");
            // Some original subprogram slots have no source. Keep these
            // entries and their parameter blocks at the same indices.
            byte[] translated = new byte[0];
            if (size > 0)
            {
                string source = Utf8.GetString(program, pos+4, size);
                string stripped = Extension.Replace(source, "");
                int count = Version.Matches(stripped).Count;
                if (count == 0 || (groups == 1 && count != 2))
                    throw new InvalidDataException("Unknown shader source");
                translated = Utf8.GetBytes(Version.Replace(stripped, Header));
            }
            int tail = pos+4+Align(translated.Length);
            var output = new byte[checked(tail + (program.Length-suffix))];
            Buffer.BlockCopy(program, 0, output, 0, pos);
            Store(output, 4, 3);
            Store(output, pos, translated.Length);
            Buffer.BlockCopy(translated, 0, output, pos+4, translated.Length);
            Buffer.BlockCopy(program, suffix, output, tail, program.Length-suffix);
            return output;
        }

        static void Select(Field node, int[] types)
        {
            if (node.FieldName == "m_SubPrograms")
            {
                var programs = node[0].Children;
                if (programs.Count == 0) return;
                programs.RemoveAll(p => !IsGL(p["m_GpuProgramType"].AsInt));
                if (programs.Count == 0) throw new InvalidDataException("Missing GLCore shader stage");
                foreach (Field p in programs)
                {
                    int i = checked((int)p["m_BlobIndex"].AsUInt);
                    if (i >= types.Length || types[i] != p["m_GpuProgramType"].AsInt)
                        throw new InvalidDataException("Shader binding mismatch");
                    p["m_GpuProgramType"].AsSByte = 3;
                }
                return;
            }
            foreach (Field f in node.Children) Select(f, types);
        }

        static Field One(Field shader, string key, int platform, int count)
        {
            var list = shader[key][0].Children;
            if (list.Count != count) throw new InvalidDataException("Mismatched shader platforms");
            var value = list[platform];
            list.Clear();
            list.Add(value);
            return value;
        }

        static List<Field> Column(Field entry, bool segmented)
        {
            if (!segmented && entry.Children.Count == 0) return new List<Field> { entry };
            if (segmented && entry.Children.Count == 1 && entry[0].Children.Count != 0)
                return entry[0].Children;
            throw new InvalidDataException("Shader table shape");
        }

        // Unity 2019.4 uses a separate block number in each directory entry.
        // Older versions store one compressed block per platform.
        public static void Convert(Field shader)
        {
            var platforms = shader["platforms"][0].Children;
            int count = platforms.Count;
            int platform = Enumerable.Range(0, count).Single(i => platforms[i].AsUInt == GlCore);
            One(shader, "platforms", platform, count).AsUInt = Gles;
            var offset = One(shader, "offsets", platform, count);
            bool segmented = offset.Children.Count != 0;
            var starts = Column(offset, segmented);
            var sizes = Column(One(shader, "compressedLengths", platform, count), segmented);
            var lengths = Column(One(shader, "decompressedLengths", platform, count), segmented);
            var blob = shader["compressedBlob"][0];
            byte[] bytes = blob.AsByteArray;
            int blocks = starts.Count;
            if (blocks != sizes.Count || blocks != lengths.Count) throw new InvalidDataException("Shader blocks");
            var input = new byte[blocks][];
            int end = 0;
            for (int i=0; i<blocks; ++i)
            {
                int pos = checked((int)starts[i].AsUInt);
                int size = checked((int)sizes[i].AsUInt);
                int length = checked((int)lengths[i].AsUInt);
                if (pos < end || size <= 0 || size > bytes.Length-pos || length <= 0 || length > 255L*size)
                    throw new InvalidDataException("Shader block bounds");
                end = pos+size;
                input[i] = LZ4Codec.Decode32(bytes, pos, size, length);
                if (input[i].Length != length) throw new InvalidDataException("Truncated shader block");
            }
            int n = Number(input[0], 0);
            int stride = segmented ? 12 : 8;
            int table = checked(4+n*stride);
            if (n == 0 || table > input[0].Length) throw new InvalidDataException("Shader directory bounds");
            var types = new int[n];
            var output = new MemoryStream[blocks];
            var ranges = new List<KeyValuePair<int,int>>[blocks];
            for (int i=0; i<blocks; ++i)
            {
                output[i] = new MemoryStream(input[i].Length);
                ranges[i] = new List<KeyValuePair<int,int>>();
            }
            output[0].Write(input[0], 0, table);
            for (int i=0; i<n; ++i)
            {
                int p = 4+i*stride;
                int pos = Number(input[0], p);
                int length = Number(input[0], p+4);
                int k = segmented ? Number(input[0], p+8) : 0;
                if (k >= blocks || length < 32 || pos > input[k].Length-length)
                    throw new InvalidDataException("Shader directory entry");
                ranges[k].Add(new KeyValuePair<int,int>(pos, length));
                byte[] raw = new byte[length];
                Buffer.BlockCopy(input[k], pos, raw, 0, length);
                types[i] = Number(raw, 4);
                byte[] program = Translate(raw);
                Store(output[0].GetBuffer(), p, checked((int)output[k].Position));
                Store(output[0].GetBuffer(), p+4, program.Length);
                output[k].Write(program, 0, program.Length);
            }
            Select(shader["m_ParsedForm"], types);
            var compressed = new MemoryStream();
            for (int i=0; i<blocks; ++i)
            {
                int cursor = i == 0 ? table : 0;
                foreach (var range in ranges[i].OrderBy(r => r.Key))
                {
                    if (cursor != range.Key) throw new InvalidDataException("Overlapping shader entries");
                    cursor += range.Value;
                }
                if (cursor != input[i].Length) throw new InvalidDataException("Shader payload mismatch");
                int size = checked((int)output[i].Length);
                var packed = LZ4Codec.Encode32(output[i].GetBuffer(), 0, size);
                starts[i].AsUInt = checked((uint)compressed.Position);
                sizes[i].AsUInt = (uint)packed.Length;
                lengths[i].AsUInt = (uint)size;
                compressed.Write(packed, 0, packed.Length);
            }
            blob.AsByteArray = compressed.ToArray();
        }
    }
}
