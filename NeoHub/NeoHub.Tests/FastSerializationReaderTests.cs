// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Collections.Generic;
using System.Text;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Exercises the FastSerializationReader read path against hand-built blobs whose byte layout
/// mirrors the serializer's writer (4-byte token-table offset, main data at offset 4, then the
/// string/object token tables). Covers the varints, tagged typed arrays, tokenized strings, and
/// the exact opening read sequence the device option maps use.
/// </summary>
public class FastSerializationReaderTests
{
    /// <summary>Builds a blob: [endPos:4][main][stringTokens][objectCount] with no object tokens.</summary>
    private static byte[] Blob(IEnumerable<byte> main, params string[] stringTokens)
        => Blob(main, objectTokenCount: 0, stringTokens);

    private static byte[] Blob(IEnumerable<byte> main, int objectTokenCount, params string[] stringTokens)
    {
        var mainBytes = new List<byte>(main);
        var tokens = new List<byte>();
        WriteVarint(tokens, stringTokens.Length);
        foreach (var s in stringTokens)
            WriteRawString(tokens, s);
        WriteVarint(tokens, objectTokenCount);

        var blob = new List<byte>();
        blob.AddRange(LE4(4 + mainBytes.Count)); // token tables start right after the main data
        blob.AddRange(mainBytes);
        blob.AddRange(tokens);
        return blob.ToArray();
    }

    private static byte[] LE4(int v) => BitConverter.GetBytes(v);
    private static byte[] LE2(ushort v) => BitConverter.GetBytes(v);

    private static void WriteVarint(List<byte> buf, long value)
    {
        ulong v = (ulong)value;
        do
        {
            byte b = (byte)(v & 0x7F);
            v >>= 7;
            if (v != 0) b |= 0x80;
            buf.Add(b);
        }
        while (v != 0);
    }

    private static void WriteRawString(List<byte> buf, string s)
    {
        var utf8 = Encoding.UTF8.GetBytes(s);
        WriteVarint(buf, utf8.Length); // BinaryReader's 7-bit length prefix
        buf.AddRange(utf8);
    }

    private static List<byte> Main() => new();

    private static void Tag(List<byte> buf, SerializedType t) => buf.Add((byte)t);

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(127)]
    [InlineData(128)]
    [InlineData(300)]
    [InlineData(0x1320)]
    [InlineData(int.MaxValue)]
    public void ReadOptimizedInt32_roundtrips(int value)
    {
        var main = Main();
        WriteVarint(main, value);
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(value, reader.ReadOptimizedInt32());
    }

    [Fact]
    public void ReadByteArray_reads_tagged_length_and_bytes()
    {
        var main = Main();
        Tag(main, SerializedType.ByteArrayType);
        WriteVarint(main, 3);
        main.AddRange(new byte[] { 0xDE, 0xAD, 0xBE });
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE }, reader.ReadByteArray());
    }

    [Fact]
    public void ReadByteArray_handles_null_and_empty()
    {
        var nullMain = Main();
        Tag(nullMain, SerializedType.NullType);
        Assert.Null(new FastSerializationReader(Blob(nullMain)).ReadByteArray());

        var emptyMain = Main();
        Tag(emptyMain, SerializedType.EmptyTypedArrayType);
        Assert.Empty(new FastSerializationReader(Blob(emptyMain)).ReadByteArray()!);
    }

    [Fact]
    public void ReadInt32Array_fully_optimized()
    {
        var main = Main();
        Tag(main, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(main, 3); // count
        WriteVarint(main, 5);
        WriteVarint(main, 0x1320);
        WriteVarint(main, 300);
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(new[] { 5, 0x1320, 300 }, reader.ReadInt32Array());
    }

    [Fact]
    public void ReadList_of_int_reads_element_tag_then_array()
    {
        var main = Main();
        Tag(main, SerializedType.Int32ArrayType);          // element-type tag
        Tag(main, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(main, 2);
        WriteVarint(main, 7);
        WriteVarint(main, 9);
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(new List<int> { 7, 9 }, reader.ReadList<int>());
    }

    [Fact]
    public void ReadList_of_ushort_reads_element_tag_then_array()
    {
        var main = Main();
        Tag(main, SerializedType.UInt16ArrayType);
        Tag(main, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(main, 2);
        WriteVarint(main, 0x0100);
        WriteVarint(main, 0x1320);
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(new List<ushort> { 0x0100, 0x1320 }, reader.ReadList<ushort>());
    }

    [Fact]
    public void ReadList_of_byte_reads_raw_bytes()
    {
        var main = Main();
        Tag(main, SerializedType.ByteArrayType);
        WriteVarint(main, 2);
        main.AddRange(new byte[] { 0x01, 0x02 });
        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(new List<byte> { 0x01, 0x02 }, reader.ReadList<byte>());
    }

    [Fact]
    public void ReadList_handles_null_and_empty()
    {
        var nullMain = Main();
        Tag(nullMain, SerializedType.NullType);
        Assert.Null(new FastSerializationReader(Blob(nullMain)).ReadList<int>());

        var emptyMain = Main();
        Tag(emptyMain, SerializedType.EmptyTypedArrayType);
        Assert.Empty(new FastSerializationReader(Blob(emptyMain)).ReadList<int>()!);
    }

    [Fact]
    public void ReadString_resolves_token_table_entry()
    {
        var main = Main();
        main.Add(0x01);        // type tag < 128 => bucket 1
        WriteVarint(main, 0);  // high index 0 => token index (0<<7)+1 = 1
        var reader = new FastSerializationReader(Blob(main, "Hello", "World"));
        Assert.Equal("World", reader.ReadString());
    }

    [Fact]
    public void ReadString_handles_special_tags()
    {
        var empty = Main();
        Tag(empty, SerializedType.EmptyStringType);
        Assert.Equal(string.Empty, new FastSerializationReader(Blob(empty)).ReadString());

        var nul = Main();
        Tag(nul, SerializedType.NullType);
        Assert.Null(new FastSerializationReader(Blob(nul)).ReadString());
    }

    [Fact]
    public void Constructor_rejects_object_token_table()
    {
        var main = Main();
        WriteVarint(main, 0); // a stray value; never read because the ctor throws first
        Assert.Throws<NotSupportedException>(() => new FastSerializationReader(Blob(main, objectTokenCount: 1)));
    }

    [Fact]
    public void Reads_option_map_header_sequence()
    {
        // Mirrors OptionIDSectionNumberMap's opening reads: raw version, ASCII file-version byte
        // array, three raw command words, then an optimized record count.
        var main = Main();
        main.AddRange(LE2(10));                       // SerializationVersion (raw ushort)
        Tag(main, SerializedType.ByteArrayType);      // SerializationFileVersion bytes
        WriteVarint(main, 3);
        main.AddRange(Encoding.ASCII.GetBytes("1.2"));
        main.AddRange(LE2(0x00F1));                    // uploadCommand
        main.AddRange(LE2(0x00F2));                    // downloadCommand
        main.AddRange(LE2(0x00F1));                    // dataResponseCommand
        WriteVarint(main, 2);                          // optionSectionNumberMaps count

        var reader = new FastSerializationReader(Blob(main));
        Assert.Equal(10, reader.ReadUInt16());
        Assert.Equal("1.2", Encoding.ASCII.GetString(reader.ReadByteArray()!));
        Assert.Equal(0x00F1, reader.ReadUInt16());
        Assert.Equal(0x00F2, reader.ReadUInt16());
        Assert.Equal(0x00F1, reader.ReadUInt16());
        Assert.Equal(2, reader.ReadOptimizedInt32());
    }
}
