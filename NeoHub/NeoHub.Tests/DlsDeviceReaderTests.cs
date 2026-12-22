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
using System.Linq;
using System.Text;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Parses hand-built device-archive headers (FastSerializationReader + DlsDeviceReader),
/// covering the identity fields, the tokenized string reads, the optional cloaked-range block,
/// older versions without the variant, and the settings dictionary that names the option-map
/// files. Synthetic device data only.
/// </summary>
public class DlsDeviceReaderTests
{
    /// <summary>Builds a device blob and encodes tokenized strings into the token table.</summary>
    private sealed class VinBuilder
    {
        private readonly List<byte> _main = new();
        private readonly List<string> _tokens = new();

        public void U16(ushort v) => _main.AddRange(BitConverter.GetBytes(v));
        public void U32(uint v) => _main.AddRange(BitConverter.GetBytes(v));
        public void Byte(byte v) => _main.Add(v);
        public void Bool(bool v) => _main.Add(v ? (byte)1 : (byte)0);

        public void ByteArray(byte[] bytes)
        {
            _main.Add((byte)SerializedType.ByteArrayType);
            Varint(_main, bytes.Length);
            _main.AddRange(bytes);
        }

        public void Str(string s) => Str(_main, s);

        private void Str(List<byte> buf, string s)
        {
            if (s.Length == 0) { buf.Add((byte)SerializedType.EmptyStringType); return; }
            int idx = TokenIndex(s);
            buf.Add((byte)(idx & 0x7F));      // tokenized tag (< 128) = bucket
            Varint(buf, idx >> 7);            // high bits
        }

        public void StrArray(IEnumerable<string> items)
        {
            var list = items.ToList();
            _main.Add((byte)SerializedType.StringArrayType);
            Varint(_main, list.Count);
            foreach (var s in list) Str(_main, s);
        }

        public void Dictionary(params (string Key, string Value)[] entries)
        {
            StrArray(entries.Select(e => e.Key));
            StrArray(entries.Select(e => e.Value));
        }

        private int TokenIndex(string s)
        {
            int i = _tokens.IndexOf(s);
            if (i < 0) { _tokens.Add(s); i = _tokens.Count - 1; }
            return i;
        }

        public byte[] Build()
        {
            var tokenTable = new List<byte>();
            Varint(tokenTable, _tokens.Count);
            foreach (var t in _tokens)
            {
                var utf8 = Encoding.UTF8.GetBytes(t);
                Varint(tokenTable, utf8.Length);
                tokenTable.AddRange(utf8);
            }
            Varint(tokenTable, 0); // no object tokens

            var blob = new List<byte>();
            blob.AddRange(BitConverter.GetBytes(4 + _main.Count));
            blob.AddRange(_main);
            blob.AddRange(tokenTable);
            return blob.ToArray();
        }

        private static void Varint(List<byte> buf, long value)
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
    }

    private static void WriteDeviceDelays(VinBuilder b)
    {
        b.Byte(9); b.U16(1); b.U16(2); b.U16(3); b.U16(4); b.Byte(0);
    }

    [Fact]
    public void Parses_identity_and_map_names()
    {
        var b = new VinBuilder();
        b.U16(17);                                   // version
        b.ByteArray(Encoding.ASCII.GetBytes("1.3.1409.16001"));
        b.Str("NA");                                 // deviceVariant (v >= 6)
        b.Bool(false);                               // no cloaked option-ID ranges
        b.Str("PowerSeries NEO");                    // deviceType
        b.Str("v1.16");                              // deviceVersion
        b.U16(0x0059);                               // deviceTypeID
        b.Byte(0x13);                                // deviceVersionID
        b.Str("TLSectionNumberID");                  // deviceProtocol
        b.U32(512);                                  // recv buffer
        b.U32(512);                                  // xmit buffer
        WriteDeviceDelays(b);
        b.Dictionary(
            ("OptionIDSectionNumberMapName", "SCW9057_v1.16.sec.bin"),
            ("OptionIDAddressMapName", "0059_01.map.bin"),
            ("SectionsFile", "PowerSeriesSCWEx.Sections.bin"),
            ("IgnoreChildrenSectionNumberMaps", "False"));

        var device = DlsDeviceReader.Parse(b.Build());

        Assert.Equal("NA", device.DeviceVariant);
        Assert.Equal("PowerSeries NEO", device.DeviceType);
        Assert.Equal("v1.16", device.DeviceVersion);
        Assert.Equal((ushort)0x0059, device.DeviceTypeId);
        Assert.Equal((byte)0x13, device.DeviceVersionId);
        Assert.Equal("TLSectionNumberID", device.DeviceProtocol);
        Assert.Equal("SCW9057_v1.16.sec.bin", device.SectionNumberMapName);
        Assert.Equal("0059_01.map.bin", device.AddressMapName);
        Assert.Equal("PowerSeriesSCWEx.Sections.bin", device.SectionsFileName);
    }

    [Fact]
    public void Skips_cloaked_option_id_ranges()
    {
        var b = new VinBuilder();
        b.U16(17);
        b.ByteArray(Encoding.ASCII.GetBytes("x"));
        b.Str("");                                   // empty variant
        b.Bool(true);                                // cloaked ranges present
        // OptionIDRangeCollection: optimized count, then 11 optimized UInt16s per range
        // (all zero here => one 0x00 byte each).
        b.Byte(0x01);                                // count = 1
        for (int i = 0; i < 11; i++) b.Byte(0x00);   // 11 varint zeros
        b.Str("HybridSystem");                       // deviceType
        b.Str("v1");
        b.U16(0x001E);
        b.Byte(0x00);
        b.Str("TLSectionNumberID");
        b.U32(256);
        b.U32(256);
        WriteDeviceDelays(b);
        b.Dictionary(("OptionIDSectionNumberMapName", "HybridSystem.sec.bin"));

        var device = DlsDeviceReader.Parse(b.Build());

        Assert.Equal("", device.DeviceVariant);
        Assert.Equal("HybridSystem", device.DeviceType);
        Assert.Equal("HybridSystem.sec.bin", device.SectionNumberMapName);
    }

    [Fact]
    public void Older_version_has_no_variant()
    {
        var b = new VinBuilder();
        b.U16(5);                                    // version < 6: no variant / cloaked block
        b.ByteArray(Encoding.ASCII.GetBytes("x"));
        b.Str("PC1404");                             // deviceType straight after fileVersion
        b.Str("v1");
        b.U16(0x001E);
        b.Byte(0x11);
        b.Str("Legacy");
        b.U32(128);
        b.U32(128);
        WriteDeviceDelays(b);
        b.Dictionary(("OptionIDSectionNumberMapName", "PC1404_Master.sec.bin"));

        var device = DlsDeviceReader.Parse(b.Build());

        Assert.Equal("", device.DeviceVariant);
        Assert.Equal("PC1404", device.DeviceType);
        Assert.Equal("Legacy", device.DeviceProtocol);
        Assert.Equal("PC1404_Master.sec.bin", device.SectionNumberMapName);
        Assert.Null(device.AddressMapName);
    }
}
