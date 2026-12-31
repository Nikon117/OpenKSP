// SPDX-License-Identifier: GPL-3.0-or-later
using System;
using System.IO;
using System.Text;
using SevenZip.Compression.LZMA;

namespace OpenKSP.Bundles
{
    // The older streamed format has a big-endian directory and a single
    // little-endian serialized file. LZMA here includes the 8-byte raw size.
    internal sealed class LegacyBundle
    {
        readonly byte[] header;
        readonly int fields;
        readonly bool web;
        readonly int start;
        public readonly byte[] Data;
        public readonly string Name;

        static int Read(byte[] bytes, int pos)
        {
            if (pos < 0 || pos > bytes.Length-4 || bytes[pos] > 127)
                throw new InvalidDataException("Legacy bundle number");
            return bytes[pos]<<24 | bytes[pos+1]<<16 | bytes[pos+2]<<8 | bytes[pos+3];
        }

        static void Write(byte[] bytes, int pos, int value)
        {
            for (int i=0; i<4; ++i) bytes[pos+3-i] = (byte)(value >> (i*8));
        }

        static int AfterString(byte[] bytes, int pos)
        {
            int end = Array.IndexOf(bytes, (byte)0, pos);
            if (end == -1) throw new InvalidDataException("Legacy bundle string");
            return end+1;
        }

        public LegacyBundle(byte[] bytes)
        {
            web = bytes[5] == (byte)'W';
            if (Read(bytes, 9) != 3) throw new InvalidDataException("Unsupported streamed bundle version");
            fields = AfterString(bytes, AfterString(bytes, 13));
            start = Read(bytes, fields+4);
            int length = Read(bytes, fields+16);
            int raw = Read(bytes, fields+20);
            if (Read(bytes, fields+12) != 1 || start < fields+32 || start > bytes.Length ||
                length != bytes.Length-start || Read(bytes, fields+24) != bytes.Length)
                throw new InvalidDataException("Unsupported streamed bundle layout");
            header = new byte[start];
            Buffer.BlockCopy(bytes, 0, header, 0, start);
            var payload = new byte[length];
            Buffer.BlockCopy(bytes, start, payload, 0, length);
            if (web && (length < 13 || BitConverter.ToInt64(payload, 5) != raw))
                throw new InvalidDataException("Legacy LZMA bounds");
            Data = web ? SevenZipHelper.Decompress(payload) : payload;
            if (Data.Length != raw || Read(Data, 0) != 1)
                throw new InvalidDataException("Expected a single serialized file");
            int p = AfterString(Data, 4);
            Name = Encoding.UTF8.GetString(Data, 4, p-5);
            FileOffset = Read(Data, p);
            FileSize = Read(Data, p+4);
            if (FileOffset < p+8 || FileOffset != Read(header, fields+28) ||
                FileSize < 24 || FileSize > raw-FileOffset)
                throw new InvalidDataException("Legacy directory bounds");
            // The stream may include up to three alignment bytes outside
            // the declared serialized file. Preserve them verbatim.
            int end = FileOffset + FileSize;
            if (end != raw && (raw % 4 != 0 || raw-end > 3))
                throw new InvalidDataException("Unexpected legacy trailing data");
            for (int i = end; i < raw; ++i)
                if (Data[i] != 0) throw new InvalidDataException("Invalid legacy padding");
        }

        public int FileOffset { get; private set; }
        public int FileSize { get; private set; }

        public byte[] Save()
        {
            var packed = web ? SevenZipHelper.Compress(Data) : Data;
            int size = checked(packed.Length + (web ? 8 : 0));
            var bytes = new byte[checked(start + size)];
            Buffer.BlockCopy(header, 0, bytes, 0, start);
            Write(bytes, fields, bytes.Length);
            Write(bytes, fields+16, size);
            Write(bytes, fields+24, bytes.Length);
            if (web)
            {
                Buffer.BlockCopy(packed, 0, bytes, start, 5);
                Buffer.BlockCopy(BitConverter.GetBytes(Data.LongLength), 0, bytes, start+5, 8);
                Buffer.BlockCopy(packed, 5, bytes, start+13, packed.Length-5);
            }
            else Buffer.BlockCopy(packed, 0, bytes, start, packed.Length);
            return bytes;
        }
    }
}
