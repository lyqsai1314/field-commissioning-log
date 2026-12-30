using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FieldCommissioningLog.Services.Reporting
{
    /// <summary>
    /// 从 TrueType Collection（.ttc，例如 C:\Windows\Fonts\msyh.ttc）中抽取单个字体面为独立 TTF 字节。
    /// PDFsharp 不能直接加载 .ttc，因此仅在运行时读取目标机系统字体并做内存抽取，绝不复制字体文件进仓库或发布包。
    /// </summary>
    public static class TrueTypeCollection
    {
        private const uint TtcfTag = 0x74746366; // 'ttcf'

        public static bool IsCollection(byte[] data)
        {
            return data != null && data.Length >= 12 && ReadU32(data, 0) == TtcfTag;
        }

        public static int GetFaceCount(byte[] data)
        {
            if (data == null || data.Length < 12) throw new InvalidDataException("字体文件过短。");
            if (ReadU32(data, 0) == TtcfTag)
            {
                return (int)ReadU32(data, 8);
            }
            return 1;
        }

        /// <summary>获取字体面的英文家族名（name 表 nameID=1），用于匹配系统字体。</summary>
        public static string GetFamilyName(byte[] data, int faceIndex)
        {
            var face = ExtractFace(data, faceIndex);
            return GetFamilyNameFromSingle(face);
        }

        public static byte[] ExtractFace(byte[] data, int faceIndex)
        {
            if (data == null || data.Length < 12) throw new InvalidDataException("字体文件过短。");
            if (ReadU32(data, 0) != TtcfTag)
            {
                if (faceIndex != 0) throw new ArgumentOutOfRangeException(nameof(faceIndex));
                return data;
            }
            int count = (int)ReadU32(data, 8);
            if (faceIndex < 0 || faceIndex >= count) throw new ArgumentOutOfRangeException(nameof(faceIndex));
            uint offset = ReadU32(data, 12 + faceIndex * 4);
            return RebuildSingleFont(data, (int)offset);
        }

        private static byte[] RebuildSingleFont(byte[] data, int dirOffset)
        {
            uint sfntVersion = ReadU32(data, dirOffset);
            int numTables = ReadU16(data, dirOffset + 4);
            if (numTables <= 0 || numTables > 512) throw new InvalidDataException("字体表数量异常。");

            var tags = new uint[numTables];
            var checksums = new uint[numTables];
            var oldOffsets = new uint[numTables];
            var lengths = new uint[numTables];

            for (int i = 0; i < numTables; i++)
            {
                int p = dirOffset + 12 + i * 16;
                tags[i] = ReadU32(data, p);
                checksums[i] = ReadU32(data, p + 4);
                oldOffsets[i] = ReadU32(data, p + 8);
                lengths[i] = ReadU32(data, p + 12);
            }

            int headerSize = 12 + 16 * numTables;
            int total = Align4(headerSize);
            var newOffsets = new int[numTables];
            for (int i = 0; i < numTables; i++)
            {
                newOffsets[i] = total;
                total = Align4(total + (int)lengths[i]);
            }

            var output = new byte[total];
            WriteU32(output, 0, sfntVersion);
            WriteU16(output, 4, (ushort)numTables);
            WriteU16(output, 6, ReadU16(data, dirOffset + 6));   // searchRange
            WriteU16(output, 8, ReadU16(data, dirOffset + 8));   // entrySelector
            WriteU16(output, 10, ReadU16(data, dirOffset + 10)); // rangeShift

            for (int i = 0; i < numTables; i++)
            {
                int p = 12 + i * 16;
                WriteU32(output, p, tags[i]);
                WriteU32(output, p + 4, 0);
                WriteU32(output, p + 8, (uint)newOffsets[i]);
                WriteU32(output, p + 12, lengths[i]);
                Buffer.BlockCopy(data, (int)oldOffsets[i], output, newOffsets[i], (int)lengths[i]);
            }

            // 找到 head 表，清空 checkSumAdjustment
            int headIndex = -1;
            for (int i = 0; i < numTables; i++)
            {
                if (tags[i] == 0x68656164u) // 'head'
                {
                    headIndex = i;
                    break;
                }
            }
            int headOffset = headIndex >= 0 ? newOffsets[headIndex] : -1;
            if (headIndex >= 0 && lengths[headIndex] >= 12)
            {
                WriteU32(output, headOffset + 8, 0);
            }

            // 重新计算每个表校验和
            uint totalChecksum = 0;
            for (int i = 0; i < numTables; i++)
            {
                uint tsum = Checksum(output, newOffsets[i], (int)lengths[i]);
                WriteU32(output, 12 + i * 16 + 4, tsum);
            }
            // 整体校验和（含所有表与目录）
            totalChecksum = Checksum(output, 0, output.Length);
            if (headOffset >= 0)
            {
                uint adjustment = unchecked(0xB1B0AFBAu - totalChecksum);
                WriteU32(output, headOffset + 8, adjustment);
            }
            return output;
        }

        private static string GetFamilyNameFromSingle(byte[] face)
        {
            int numTables = ReadU16(face, 4);
            int nameOffset = -1;
            int nameLength = 0;
            for (int i = 0; i < numTables; i++)
            {
                int p = 12 + i * 16;
                if (ReadU32(face, p) == 0x6E616D65) // 'name'
                {
                    nameOffset = (int)ReadU32(face, p + 8);
                    nameLength = (int)ReadU32(face, p + 12);
                    break;
                }
            }
            if (nameOffset < 0) return string.Empty;
            int count = ReadU16(face, nameOffset + 2);
            int stringOffset = ReadU16(face, nameOffset + 4);
            for (int i = 0; i < count; i++)
            {
                int p = nameOffset + 6 + i * 12;
                int platformId = ReadU16(face, p);
                int nameId = ReadU16(face, p + 6);
                int length = ReadU16(face, p + 8);
                int offset = ReadU16(face, p + 10);
                if (nameId != 1) continue;
                int start = nameOffset + stringOffset + offset;
                if (start + length > face.Length) continue;
                if (platformId == 3)
                {
                    return Encoding.BigEndianUnicode.GetString(face, start, length);
                }
                if (platformId == 1)
                {
                    return Encoding.GetEncoding(28591).GetString(face, start, length);
                }
            }
            return string.Empty;
        }

        private static int Align4(int value) { return (value + 3) & ~3; }

        private static uint Checksum(byte[] data, int offset, int length)
        {
            uint sum = 0;
            int end = offset + length;
            for (int p = offset; p + 4 <= end; p += 4)
            {
                sum = unchecked(sum + ReadU32(data, p));
            }
            int rem = length & 3;
            if (rem != 0)
            {
                uint last = 0;
                int p = end - rem;
                for (int i = 0; i < rem; i++)
                {
                    last |= (uint)data[p + i] << (24 - 8 * i);
                }
                sum = unchecked(sum + last);
            }
            return sum;
        }

        private static ushort ReadU16(byte[] d, int o) { return (ushort)((d[o] << 8) | d[o + 1]); }
        private static uint ReadU32(byte[] d, int o) { return ((uint)d[o] << 24) | ((uint)d[o + 1] << 16) | ((uint)d[o + 2] << 8) | d[o + 3]; }
        private static void WriteU16(byte[] d, int o, ushort v) { d[o] = (byte)(v >> 8); d[o + 1] = (byte)v; }
        private static void WriteU32(byte[] d, int o, uint v) { d[o] = (byte)(v >> 24); d[o + 1] = (byte)(v >> 16); d[o + 2] = (byte)(v >> 8); d[o + 3] = (byte)v; }
    }
}
