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

using System.Collections.Generic;
using System.Linq;
using System.Text;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Exercises the <c>.com.vin</c> option-graph reader (<see cref="DlsDeviceOptions"/>) and the
/// serializer-advance primitives it relies on, against hand-built blobs. All test data is
/// synthetic — no DSC catalog bytes or labels appear here.
/// </summary>
public class DlsDeviceOptionsTests
{
    // ---- blob/byte helpers (mirror the serializer writer) --------------------------------

    private static byte[] Blob(IEnumerable<byte> main, params string[] stringTokens)
    {
        var mainBytes = new List<byte>(main);
        var tokens = new List<byte>();
        WriteVarint(tokens, stringTokens.Length);
        foreach (var s in stringTokens) WriteRawString(tokens, s);
        WriteVarint(tokens, 0); // object token count

        var blob = new List<byte>();
        blob.AddRange(BitConverter.GetBytes(4 + mainBytes.Count));
        blob.AddRange(mainBytes);
        blob.AddRange(tokens);
        return blob.ToArray();
    }

    private static void WriteVarint(List<byte> buf, long value)
    {
        ulong v = (ulong)value;
        do { byte b = (byte)(v & 0x7F); v >>= 7; if (v != 0) b |= 0x80; buf.Add(b); } while (v != 0);
    }

    private static void WriteRawString(List<byte> buf, string s)
    {
        var utf8 = Encoding.UTF8.GetBytes(s);
        WriteVarint(buf, utf8.Length);
        buf.AddRange(utf8);
    }

    private static void Tag(List<byte> buf, SerializedType t) => buf.Add((byte)t);
    private static void I32(List<byte> buf, int v) => buf.AddRange(BitConverter.GetBytes(v));

    // ---- NRBF skip -----------------------------------------------------------------------

    [Fact]
    public void SkipBinaryFormatterObject_lands_exactly_after_message_end()
    {
        // A minimal MS-NRBF graph: header, one class with a single Int32 member, message-end.
        var nrbf = new List<byte>();
        nrbf.Add(0x00); I32(nrbf, 1); I32(nrbf, -1); I32(nrbf, 1); I32(nrbf, 0); // SerializationHeader
        nrbf.Add(0x05);                        // ClassWithMembersAndTypes
        I32(nrbf, 1);                          // object id
        WriteRawString(nrbf, "MyClass");       // class name (multi-byte: guards the length-prefix)
        I32(nrbf, 1);                          // member count
        WriteRawString(nrbf, "value");         // member name
        nrbf.Add(0x00);                        // BinaryTypeEnum: Primitive
        nrbf.Add(0x08);                        // PrimitiveTypeEnum: Int32
        I32(nrbf, 2);                          // library id
        I32(nrbf, 0x12345678);                 // the Int32 member value
        nrbf.Add(0x0B);                        // MessageEnd

        var main = new List<byte>(nrbf);
        main.Add(0xAB);                        // sentinel byte that must remain unread
        var reader = new FastSerializationReader(Blob(main));

        reader.SkipBinaryFormatterObject();

        // Reader starts at offset 4 (after the token-table offset header); the NRBF graph is nrbf.Count
        // bytes, so the sentinel sits at 4 + nrbf.Count.
        Assert.Equal(4 + nrbf.Count, reader.BaseStream.Position);
        Assert.Equal(0xAB, reader.ReadByte());
    }

    // ---- optimized DateTime --------------------------------------------------------------

    [Fact]
    public void SkipOptimizedDateTime_date_only_consumes_three_bytes()
    {
        var main = new List<byte> { 0x01, 0x02, 0x03, 0x99 }; // high bit of the 3-byte vector clear
        var reader = new FastSerializationReader(Blob(main));
        reader.SkipOptimizedDateTime();
        Assert.Equal(0x99, reader.ReadByte());
    }

    // ---- Dictionary<int,string> ----------------------------------------------------------

    [Fact]
    public void SkipDictionaryIntString_consumes_key_and_value_arrays()
    {
        var main = new List<byte>();
        Tag(main, SerializedType.Int32ArrayType);                 // keys
        Tag(main, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(main, 2);
        WriteVarint(main, 10);
        WriteVarint(main, 20);
        Tag(main, SerializedType.StringArrayType);                // values
        WriteVarint(main, 2);
        Tag(main, SerializedType.EmptyStringType);
        Tag(main, SerializedType.EmptyStringType);
        main.Add(0x77);                                           // sentinel

        var reader = new FastSerializationReader(Blob(main));
        reader.SkipDictionaryIntString();
        Assert.Equal(0x77, reader.ReadByte());
    }

    // ---- end-to-end option graph ---------------------------------------------------------

    [Fact]
    public void Parse_reads_option_ids_and_data_types()
    {
        var options = DlsDeviceOptionsReader.Parse(BuildArchive()).Options;

        Assert.Equal(2, options.Count);

        Assert.Equal(DlsOptionDataType.Bool, options[0].DataType);
        Assert.Equal((ushort)7, options[0].Option.CategoryId);
        Assert.Equal((ushort)40, options[0].Option.TypeId);

        Assert.Equal(DlsOptionDataType.UInt, options[1].DataType);
        Assert.Equal((ushort)8, options[1].Option.CategoryId);
        Assert.Equal((ushort)123, options[1].Option.TypeId);
    }

    // Build a minimal device archive (version 16): header + empty tables + two options
    // (a bool-enabled option and a number option).
    private static byte[] BuildArchive()
    {
        var main = new List<byte>();

        main.AddRange(BitConverter.GetBytes((ushort)16));   // SerializationVersion
        Tag(main, SerializedType.ByteArrayType);            // file version
        WriteVarint(main, 3);
        main.AddRange(Encoding.ASCII.GetBytes("1.0"));

        // version >= 6: device variant string, then "no range collection"
        Tag(main, SerializedType.EmptyStringType);
        main.Add(0x00);                                     // ReadBoolean(false)

        Tag(main, SerializedType.EmptyStringType);          // device type
        Tag(main, SerializedType.EmptyStringType);          // device version
        main.AddRange(BitConverter.GetBytes((ushort)0x1234)); // device type id
        main.Add(0x10);                                     // device version id
        Tag(main, SerializedType.EmptyStringType);          // protocol

        main.AddRange(BitConverter.GetBytes(0u));           // receive buffer
        main.AddRange(BitConverter.GetBytes(0u));           // transmit buffer
        main.Add(0x00);                                     // device-delays length
        main.AddRange(BitConverter.GetBytes((ushort)0));
        main.AddRange(BitConverter.GetBytes((ushort)0));
        main.AddRange(BitConverter.GetBytes((ushort)0));
        main.AddRange(BitConverter.GetBytes((ushort)0));
        main.Add(0x00);                                     // device-delays flags

        Tag(main, SerializedType.EmptyObjectArrayType);     // settings keys (empty)
        Tag(main, SerializedType.EmptyObjectArrayType);     // settings values (empty)

        WriteVarint(main, 0);                               // upload template count
        WriteVarint(main, 0);                               // download template count
        WriteVarint(main, 0);                               // execute template count
        for (int i = 0; i < 13; i++) WriteVarint(main, 0);  // 13 empty index-table blocks
        WriteVarint(main, 0);                               // empty pair table
        Tag(main, SerializedType.EmptyTypedArrayType);      // int list 1
        Tag(main, SerializedType.EmptyTypedArrayType);      // int list 2

        // option list (version >= 16 grouped form): total = 2
        WriteVarint(main, 2);

        // run: DeviceBoolOptionEnabled (5), count 1
        main.Add((byte)DeviceOptionType.DeviceBoolOptionEnabled);
        WriteVarint(main, 1);
        WriteOptionId(main, category: 7, type: 40);
        main.Add(0x00);                                     // BatchTags

        // run: DeviceNumberOption (9), count 1
        main.Add((byte)DeviceOptionType.DeviceNumberOption);
        WriteVarint(main, 1);
        WriteOptionId(main, category: 8, type: 123);
        main.Add(0x00);                                     // BatchTags
        WriteVarint(main, 5);                               // current value (not the default sentinel)
        main.Add(0x00);                                     // NumberType

        return Blob(main);
    }

    private static void WriteOptionId(List<byte> buf, ushort category, ushort type)
    {
        buf.Add(0x00);                 // flags: only categoryId + typeId present
        WriteVarint(buf, category);
        WriteVarint(buf, type);
    }
}
