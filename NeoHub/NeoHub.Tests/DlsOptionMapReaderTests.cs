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
/// Parses hand-built option-map blobs end to end (FastSerializationReader + DlsOptionMapReader),
/// covering command-code defaults and overrides, option-id flag combinations, plain vs masked
/// maps, multi-section ids, and the virtual/module byte. Synthetic section and option numbers
/// only - no catalog data.
/// </summary>
public class DlsOptionMapReaderTests
{
    // ---- blob framing (shared with FastSerializationReader's layout) ---------------------

    private static byte[] Blob(IEnumerable<byte> main)
    {
        var mainBytes = new List<byte>(main);
        var tokens = new List<byte>();
        WriteVarint(tokens, 0); // no string tokens
        WriteVarint(tokens, 0); // no object tokens

        var blob = new List<byte>();
        blob.AddRange(BitConverter.GetBytes(4 + mainBytes.Count));
        blob.AddRange(mainBytes);
        blob.AddRange(tokens);
        return blob.ToArray();
    }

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

    private static void Tag(List<byte> buf, SerializedType t) => buf.Add((byte)t);
    private static void U16(List<byte> buf, ushort v) => buf.AddRange(BitConverter.GetBytes(v));

    private static void ByteArray(List<byte> buf, byte[] bytes)
    {
        Tag(buf, SerializedType.ByteArrayType);
        WriteVarint(buf, bytes.Length);
        buf.AddRange(bytes);
    }

    private static void UShortList(List<byte> buf, params ushort[] values)
    {
        Tag(buf, SerializedType.UInt16ArrayType);
        Tag(buf, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(buf, values.Length);
        foreach (var v in values) WriteVarint(buf, v);
    }

    private static void ByteList(List<byte> buf, params byte[] values)
    {
        Tag(buf, SerializedType.ByteArrayType);
        WriteVarint(buf, values.Length);
        buf.AddRange(values);
    }

    // ---- option-map building -------------------------------------------------------------

    private static void OptionIdSimple(List<byte> buf, ushort categoryId, ushort typeId)
    {
        buf.Add(0x00); // no optional parts
        WriteVarint(buf, categoryId);
        WriteVarint(buf, typeId);
    }

    private static void Section(List<byte> buf, ushort[] numbers, byte index, byte moduleRaw, byte[] subLengths, byte length)
    {
        UShortList(buf, numbers);
        buf.Add(index);
        buf.Add(moduleRaw);
        ByteList(buf, subLengths);
        buf.Add(length);
    }

    [Fact]
    public void Parses_commands_plain_and_masked_maps()
    {
        var main = new List<byte>();
        U16(main, 10);                 // SerializationVersion
        ByteArray(main, Encoding.ASCII.GetBytes("1.2"));
        U16(main, 0x00F1);             // upload
        U16(main, 0x00F2);             // download
        U16(main, 0x00F3);             // dataResponse
        U16(main, 0x00F4);             // isDefault
        U16(main, 0x00F5);             // resetToDefault
        U16(main, 0x00F6);             // isDefaultResponse
        WriteVarint(main, 2);          // map count

        // Map 0: plain, single section, no mask.
        main.Add(0x00);                // MapKind.Plain
        OptionIdSimple(main, categoryId: 10, typeId: 20);
        WriteVarint(main, 1);          // section count
        Section(main, new ushort[] { 0x1320 }, index: 0, moduleRaw: 0x00, subLengths: Array.Empty<byte>(), length: 2);
        main.Add(0x00);                // hidden = false

        // Map 1: masked, two sections, with a category index on the option id.
        main.Add(0x01);                // MapKind.Masked
        main.Add(0x01);                // option-id flags: categoryIndex present
        WriteVarint(main, 11);         // categoryId
        WriteVarint(main, 3);          // categoryIndex
        WriteVarint(main, 21);         // typeId
        WriteVarint(main, 2);          // section count
        Section(main, new ushort[] { 0x0100 }, index: 5, moduleRaw: 0x82, subLengths: Array.Empty<byte>(), length: 1);
        Section(main, new ushort[] { 0x0059, 0x005A }, index: 0, moduleRaw: 0x01, subLengths: new byte[] { 1, 1 }, length: 2);
        main.Add(0x01);                // hidden = true
        ByteList(main, 0x0F);          // mask for section 0
        ByteList(main, 0xFF, 0x0F);    // mask for section 1
        WriteVarint(main, 0);          // transform count
        WriteVarint(main, 0);          // transform assignments
        Tag(main, SerializedType.SingleCharStringType); main.Add((byte)'7');   // section-number prefix

        var map = DlsOptionMapReader.Parse(Blob(main));

        Assert.Equal(0x00F1, map.UploadCommand);
        Assert.Equal(0x00F2, map.DownloadCommand);
        Assert.Equal(0x00F3, map.DataResponseCommand);
        Assert.Equal(0x00F4, map.IsDefaultCommand);
        Assert.Equal(0x00F5, map.ResetToDefaultCommand);
        Assert.Equal(0x00F6, map.IsDefaultResponseCommand);
        Assert.Equal("7", map.SectionNumberPrefix);
        Assert.Equal(2, map.Options.Count);

        var plain = map.Options[0];
        Assert.Equal((ushort)10, plain.Option.CategoryId);
        Assert.Equal((ushort)20, plain.Option.TypeId);
        Assert.Null(plain.Option.CategoryIndex);
        Assert.Null(plain.Option.PartitionIndex);
        var s0 = Assert.Single(plain.Sections);
        Assert.Equal(new ushort[] { 0x1320 }, s0.SectionNumbers);
        Assert.Equal((byte)0, s0.Index);
        Assert.Equal((byte)0, s0.ModuleNumber);
        Assert.False(s0.Virtual);
        Assert.Equal((byte)2, s0.Length);
        Assert.Null(s0.Mask);

        var masked = map.Options[1];
        Assert.Equal((ushort)11, masked.Option.CategoryId);
        Assert.Equal((ushort)3, masked.Option.CategoryIndex);
        Assert.Equal((ushort)21, masked.Option.TypeId);
        Assert.Null(masked.Option.TypeIndex);
        Assert.Equal(2, masked.Sections.Count);

        var m0 = masked.Sections[0];
        Assert.Equal(new ushort[] { 0x0100 }, m0.SectionNumbers);
        Assert.Equal((byte)5, m0.Index);
        Assert.Equal((byte)2, m0.ModuleNumber);   // 0x82 & 0x7F
        Assert.True(m0.Virtual);                   // 0x82 & 0x80
        Assert.Equal((byte)1, m0.Length);
        Assert.Equal(new byte[] { 0x0F }, m0.Mask!);

        var m1 = masked.Sections[1];
        Assert.Equal(new ushort[] { 0x0059, 0x005A }, m1.SectionNumbers);
        Assert.Equal((byte)0, m1.Index);
        Assert.Equal((byte)1, m1.ModuleNumber);
        Assert.False(m1.Virtual);
        Assert.Equal(new byte[] { 1, 1 }, m1.SubSectionLengths);
        Assert.Equal((byte)2, m1.Length);
        Assert.Equal(new byte[] { 0xFF, 0x0F }, m1.Mask!);
    }

    [Fact]
    public void Older_version_uses_default_command_codes()
    {
        var main = new List<byte>();
        U16(main, 2);                  // version < 7: no command fields on the wire
        ByteArray(main, Encoding.ASCII.GetBytes("x"));
        WriteVarint(main, 0);          // map count

        var map = DlsOptionMapReader.Parse(Blob(main));

        Assert.Equal(241, map.UploadCommand);
        Assert.Equal(242, map.DownloadCommand);
        Assert.Equal(241, map.DataResponseCommand);
        Assert.Equal(243, map.IsDefaultCommand);
        Assert.Equal(244, map.ResetToDefaultCommand);
        Assert.Equal(243, map.IsDefaultResponseCommand);
        Assert.Empty(map.Options);
    }

    [Fact]
    public void Reads_full_option_id_flag_combinations()
    {
        var main = new List<byte>();
        U16(main, 10);
        ByteArray(main, Encoding.ASCII.GetBytes("1"));
        U16(main, 1); U16(main, 2); U16(main, 1);       // v>=7 commands
        U16(main, 3); U16(main, 4); U16(main, 3);       // v>=10 commands
        WriteVarint(main, 1);                            // map count

        main.Add(0x00);                                  // plain
        // flags 0x55 => categoryIndex (0x01) + typeIndex (0x04) + type2 (0x10) + partitionIndex (0x40)
        main.Add(0x55);
        WriteVarint(main, 100);  // categoryId
        WriteVarint(main, 101);  // categoryIndex
        WriteVarint(main, 102);  // typeId
        WriteVarint(main, 103);  // typeIndex
        WriteVarint(main, 104);  // type2Id
        WriteVarint(main, 105);  // type2Index
        WriteVarint(main, 106);  // partitionIndex
        WriteVarint(main, 1);                            // section count
        Section(main, new ushort[] { 0x0007 }, index: 0, moduleRaw: 0x00, subLengths: Array.Empty<byte>(), length: 1);
        main.Add(0x00);                                  // hidden
        WriteVarint(main, 0);          // transform count
        WriteVarint(main, 0);          // transform assignments
        Tag(main, SerializedType.EmptyStringType);   // section-number prefix

        var map = DlsOptionMapReader.Parse(Blob(main));
        var opt = Assert.Single(map.Options).Option;

        Assert.Equal((ushort)100, opt.CategoryId);
        Assert.Equal((ushort)101, opt.CategoryIndex);
        Assert.Equal((ushort)102, opt.TypeId);
        Assert.Equal((ushort)103, opt.TypeIndex);
        Assert.Equal((ushort)104, opt.Type2Id);
        Assert.Equal((ushort)105, opt.Type2Index);
        Assert.Equal((ushort)106, opt.PartitionIndex);
    }

    [Fact]
    public void Transforms_are_attached_to_the_options_they_are_assigned_to()
    {
        var main = new List<byte>();
        U16(main, 3);
        ByteArray(main, Encoding.ASCII.GetBytes("1"));
        WriteVarint(main, 3);                            // map count
        for (ushort i = 0; i < 3; i++)
        {
            main.Add(i == 1 ? (byte)0x00 : (byte)0x02);  // transform-masked, plain, transform-masked
            OptionIdSimple(main, categoryId: 1, typeId: i);
            WriteVarint(main, 1);
            Section(main, new ushort[] { i }, index: 0, moduleRaw: 0, subLengths: Array.Empty<byte>(), length: 1);
            main.Add(0x00);
            if (i != 1) ByteList(main, 0xFF);
        }
        WriteVarint(main, 1);                            // one transform
        main.Add((byte)DlsByteTransformKind.Substitute);
        WriteVarint(main, 2); main.Add(0); main.Add(1);
        WriteVarint(main, 2); main.Add(0x10); main.Add(0x25);
        WriteVarint(main, 1);                            // one assignment: second transform-masked map
        WriteVarint(main, 1);
        Tag(main, SerializedType.Int32ArrayType);
        Tag(main, SerializedType.FullyOptimizedTypedArrayType);
        WriteVarint(main, 1); WriteVarint(main, 0);
        Tag(main, SerializedType.EmptyStringType);       // section-number prefix

        var map = DlsOptionMapReader.Parse(Blob(main));

        Assert.Empty(map.Options[0].Transforms);
        Assert.Empty(map.Options[1].Transforms);
        Assert.Equal(new byte[] { 0x25 }, map.Options[2].ToSectionBytes(new byte[] { 1 }));
        Assert.Equal(new byte[] { 0 }, map.Options[2].ToValue(new byte[] { 0x10 }));
    }

    // Opt-in, as the .vin catalog check: set NEOHUB_DLS_ARCHIVES to a DLS install's Archives directory.
    // Whatever a panel could hold, a value that can be shown must write back as the same value.
    [Fact]
    public void Catalog_values_round_trip_when_install_is_present()
    {
        var dir = Environment.GetEnvironmentVariable("NEOHUB_DLS_ARCHIVES");
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            return;

        var files = Directory.GetFiles(dir).ToDictionary(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase);
        // One device per section map: the others only repeat it.
        var devices = files.Where(f => f.Key.EndsWith(".com.vin", StringComparison.OrdinalIgnoreCase))
            .Select(f => File.ReadAllBytes(f.Value))
            .Select(data => (data, map: DlsDeviceReader.Parse(data).SectionNumberMapName))
            .Where(d => d.map is not null && files.ContainsKey(d.map))
            .DistinctBy(d => d.map)
            .ToList();
        Assert.NotEmpty(devices);

        var failures = new System.Collections.Concurrent.ConcurrentBag<string>();
        Parallel.ForEach(devices, new ParallelOptions { MaxDegreeOfParallelism = 4 }, device =>
        {
            var typed = DlsDeviceOptionsReader.Parse(device.data).Options.GroupBy(o => o.Option).ToDictionary(g => g.Key, g => g.First());
            var random = new Random(1);
            foreach (var option in DlsOptionMapReader.Parse(File.ReadAllBytes(files[device.map!])).Options)
            {
                var codec = new DlsOptionValueCodec(option, typed.GetValueOrDefault(option.Option));
                var sample = new byte[option.Sections.Sum(s => s.Length)];
                random.NextBytes(sample);
                foreach (var raw in new[] { new byte[sample.Length], sample })
                {
                    if (!codec.CanWrite || codec.Decode(raw) is not { } text) continue;
                    var written = codec.Encode(text, out var problem);
                    if (written is null || codec.Decode(written) != text)
                        failures.Add($"{device.map} {option.Option} {codec.Kind} {Convert.ToHexString(raw)} -> '{text}' -> {(written is null ? problem : Convert.ToHexString(written))}");
                }
            }
        });
        Assert.True(failures.IsEmpty, $"{failures.Count} failed:\n" + string.Join("\n", failures.Take(15)));
    }
}
