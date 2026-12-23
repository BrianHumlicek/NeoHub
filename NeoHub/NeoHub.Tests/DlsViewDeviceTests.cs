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
using System.IO;
using System.Linq;
using System.Text;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Exercises the <c>.vin</c> ViewDevice reader (<see cref="DlsViewDeviceReader"/> →
/// <see cref="DlsOptionTree"/>): the group→children hierarchy from the view index table, the
/// option→description phrase-id join, and the read-only/hidden flags. All structural test data is
/// synthetic — no DSC catalog bytes or label text appear here. A separate catalog check runs only
/// when an install path is supplied, and asserts counts/structure only.
/// </summary>
public class DlsViewDeviceTests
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
    private static void U16(List<byte> buf, ushort v) => buf.AddRange(BitConverter.GetBytes(v));
    private static void U32(List<byte> buf, uint v) => buf.AddRange(BitConverter.GetBytes(v));

    // An int list in the List<int> wire form: element-type tag, optimize tag, count, varint elements.
    private static void IntList(List<byte> buf, params int[] values)
    {
        Tag(buf, SerializedType.Int32ArrayType);
        Tag(buf, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(buf, values.Length);
        foreach (var v in values) WriteVarint(buf, v);
    }

    private static void EmptyIntList(List<byte> buf) => Tag(buf, SerializedType.EmptyTypedArrayType);

    // A BitArray: the type tag, an optimized bit length, then ceil(length/8) packed bytes.
    private static void BitArrayBlob(List<byte> buf, int length, params byte[] packed)
    {
        Tag(buf, SerializedType.BitArrayType);
        WriteVarint(buf, length);
        buf.AddRange(packed);
    }

    private static void OptionId(List<byte> buf, ushort category, ushort type)
    {
        buf.Add(0x00);                 // flags: only categoryId + typeId present
        WriteVarint(buf, category);
        WriteVarint(buf, type);
    }

    // ---- synthetic end-to-end tree -------------------------------------------------------

    // Four options: 0 = bool leaf (C1/T10), 1 = number leaf (C1/T11), 2 = sub-group (C1/T1),
    // 3 = root group (C2/T40). Table G makes 2's children {0,1} and 3's child {2}, so the tree is
    // root(3) → group(2) → [bool(0), number(1)]. Option 0 is hidden, option 1 is read-only.
    private static byte[] BuildViewArchive()
    {
        var main = new List<byte>();

        // header (version 16)
        U16(main, 16);
        Tag(main, SerializedType.ByteArrayType); WriteVarint(main, 3); main.AddRange(Encoding.ASCII.GetBytes("1.0"));
        Tag(main, SerializedType.EmptyStringType);          // file name
        Tag(main, SerializedType.EmptyStringType);          // device type
        Tag(main, SerializedType.EmptyStringType);          // device version
        Tag(main, SerializedType.EmptyStringType);          // device variant (version >= 12)
        U16(main, 0x0059);                                  // device type id
        main.Add(0x10);                                     // device version id
        main.Add(0x01);                                     // device category
        main.Add(0x00);                                     // reserved
        main.Add(0x00);                                     // can be alone
        main.Add(0x00);                                     // accepts shared connection
        U32(main, 0);                                       // device display phrase
        Tag(main, SerializedType.EmptyObjectArrayType);     // settings keys
        Tag(main, SerializedType.EmptyObjectArrayType);     // settings values
        for (int i = 0; i < 4; i++) WriteVarint(main, 0);   // DevicePropertiesContainer (version >= 15)

        // index tables
        IntList(main, 0, 1, 2, 3);                          // allViewOptionDescriptionIndexes: opt i -> desc i
        BitArrayBlob(main, 4, 0x02);                        // allViewOptionsReadOnly: bit 1 -> option 1
        BitArrayBlob(main, 4, 0x01);                        // allViewOptionsHidden: bit 0 -> option 0

        for (int i = 0; i < 4; i++) WriteVarint(main, 0);   // A..D int-list tables (empty)
        for (int i = 0; i < 2; i++) WriteVarint(main, 0);   // E,F pair tables (empty)

        // G: allViewOptionGroupViewOptionIndexes
        WriteVarint(main, 2);                               // two group entries
        WriteVarint(main, 2); WriteVarint(main, 3);         // group index 2, 3 sub-lists
        IntList(main, 0, 1, 2);                             //   leaves 0,1 + self 2
        EmptyIntList(main);                                 //   sub-groups
        EmptyIntList(main);                                 //   dependants
        WriteVarint(main, 3); WriteVarint(main, 3);         // group index 3, 3 sub-lists
        IntList(main, 3);                                   //   self only
        IntList(main, 2);                                   //   sub-group 2
        EmptyIntList(main);                                 //   dependants

        WriteVarint(main, 0);                               // H: group-action table (empty)
        IntList(main, 3);                                   // viewDeviceViewOptionIndexes: root = group 3
        EmptyIntList(main);                                 // viewDeviceActionIndexes

        // description pool: (short, long) phrase ids, args modifier empty
        WriteVarint(main, 4);
        U32(main, 100); U32(main, 200); Tag(main, SerializedType.EmptyTypedArrayType);
        U32(main, 101); U32(main, 201); Tag(main, SerializedType.EmptyTypedArrayType);
        U32(main, 102); U32(main, 202); Tag(main, SerializedType.EmptyTypedArrayType);
        U32(main, 103); U32(main, 203); Tag(main, SerializedType.EmptyTypedArrayType);

        WriteVarint(main, 0);                               // validater pool (empty)

        // option list (version >= 16 grouped form): total 4
        WriteVarint(main, 4);

        // run: ViewBoolOptionEnabled, count 1 -> option index 0
        main.Add((byte)ViewOptionType.ViewBoolOptionEnabled);
        WriteVarint(main, 1);
        OptionId(main, 1, 10); main.Add(0x00); main.Add(0x00); // id + BatchTags + ViewBool extra (!=0xFF)

        // run: ViewNumberOption, count 1 -> option index 1
        main.Add((byte)ViewOptionType.ViewNumberOption);
        WriteVarint(main, 1);
        OptionId(main, 1, 11); main.Add(0x00); WriteVarint(main, 5); // id + BatchTags + current value

        // run: ViewOptionGroup, count 2 -> option indexes 2, 3
        main.Add((byte)ViewOptionType.ViewOptionGroup);
        WriteVarint(main, 2);
        OptionId(main, 1, 1); main.Add(0x00); Tag(main, SerializedType.EmptyStringType);   // index 2
        OptionId(main, 2, 40); main.Add(0x00); Tag(main, SerializedType.EmptyStringType);  // index 3

        return Blob(main);
    }

    [Fact]
    public void Parse_builds_group_hierarchy_with_phrases_and_flags()
    {
        var tree = DlsViewDeviceReader.Parse(BuildViewArchive());

        Assert.Equal((ushort)0x0059, tree.DeviceTypeId);
        Assert.Equal((byte)0x10, tree.DeviceVersionId);
        Assert.Equal(4, tree.ByOption.Count);

        // One root group (C2/T40), holding one sub-group (C1/T1), holding the two leaves.
        var root = Assert.Single(tree.Roots);
        Assert.Equal(DlsViewOptionKind.Group, root.Kind);
        Assert.Equal((ushort)2, root.Option.CategoryId);
        Assert.Equal((ushort)40, root.Option.TypeId);
        Assert.Equal(103u, root.ShortPhraseId);
        Assert.Equal(203u, root.LongPhraseId);

        var subGroup = Assert.Single(root.Children);
        Assert.Equal(DlsViewOptionKind.Group, subGroup.Kind);
        Assert.Equal((ushort)1, subGroup.Option.TypeId);

        Assert.Equal(2, subGroup.Children.Count);
        var boolNode = subGroup.Children[0];
        var numberNode = subGroup.Children[1];

        Assert.Equal(DlsViewOptionKind.Bool, boolNode.Kind);
        Assert.Equal((ushort)10, boolNode.Option.TypeId);
        Assert.Equal(100u, boolNode.ShortPhraseId);
        Assert.True(boolNode.Hidden);       // bit 0 of the hidden array

        Assert.Equal(DlsViewOptionKind.Number, numberNode.Kind);
        Assert.Equal((ushort)11, numberNode.Option.TypeId);
        Assert.True(numberNode.ReadOnly);   // bit 1 of the read-only array

        // Join by OptionId works for a leaf.
        var byId = tree.ByOption[new OptionId { CategoryId = 1, TypeId = 11 }];
        Assert.Equal(DlsViewOptionKind.Number, byId.Kind);
    }

    // ---- catalog check (opt-in; structure/counts only, no labels) ------------------------

    // Set NEOHUB_DLS_ARCHIVES to a DLS install's Archives directory to parse every .vin there and
    // assert they all read cleanly. Skipped (no-op) when the variable is not set, so CI without an
    // install stays green. Reads the user's own install at runtime and asserts only counts/structure.
    [Fact]
    public void Catalog_vin_files_all_parse_when_install_is_present()
    {
        var dir = Environment.GetEnvironmentVariable("NEOHUB_DLS_ARCHIVES");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;

        var vinFiles = Directory.EnumerateFiles(dir, "*.vin", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".com.vin", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.NotEmpty(vinFiles);

        var failures = new List<string>();
        foreach (var file in vinFiles)
        {
            try
            {
                var tree = DlsViewDeviceReader.Parse(File.ReadAllBytes(file));
                Assert.NotEmpty(tree.ByOption);
                Assert.NotEmpty(tree.Roots);
            }
            catch (Exception ex)
            {
                failures.Add($"{Path.GetFileName(file)}: {ex.GetType().Name} {ex.Message}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count}/{vinFiles.Count} .vin failed:\n" + string.Join("\n", failures.Take(10)));

        // Pin the reference device's shape to the known ground truth when it is present.
        var scw = vinFiles.FirstOrDefault(f =>
            Path.GetFileName(f).Equals("SCW9057_v1.0.vin", StringComparison.OrdinalIgnoreCase));
        if (scw is not null)
        {
            var tree = DlsViewDeviceReader.Parse(File.ReadAllBytes(scw));
            Assert.Equal(9, tree.Roots.Count);
            Assert.Equal(2192, tree.ByOption.Count);                         // nodes reachable from the roots
            Assert.Equal(140, tree.ByOption.Values.Count(n => n.IsGroup));
            Assert.Equal(2052, tree.ByOption.Values.Count(n => !n.IsGroup)); // every leaf is in the tree
        }
    }
}
