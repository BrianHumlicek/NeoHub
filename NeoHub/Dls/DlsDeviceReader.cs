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

using System.Text;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// Reads a DLS device archive header into a <see cref="DlsDevice"/>. Re-expresses the opening
/// of CommunicationDevice's deserialization: it reads the identity fields and the settings
/// dictionary (which names the option-map files), and stops there — the rest of the archive
/// (the full option/action graph) is not needed to resolve which maps a device uses. Parsing a
/// DLS install file, so it lives in the DLS reader assembly; it produces the wire-vocabulary
/// <see cref="DlsDevice"/> defined in DSC.TLink.
/// </summary>
internal static class DlsDeviceReader
{
    public static DlsDevice Parse(byte[] data) => ReadDevice(new FastSerializationReader(data));

    /// <summary>
    /// Read the device header and settings from an already-constructed reader, leaving the reader
    /// positioned immediately after the settings dictionary (at the start of the template/option
    /// graph). Shared with <c>DlsDeviceOptionsReader</c>, which continues into the option list.
    /// </summary>
    internal static DlsDevice ReadDevice(FastSerializationReader reader)
    {
        ushort version = reader.ReadUInt16();
        reader.SerializationVersion = version;
        reader.SerializationFileVersion = Encoding.ASCII.GetString(reader.ReadByteArray() ?? Array.Empty<byte>());

        string deviceVariant = "";
        if (version >= 6)
        {
            deviceVariant = reader.ReadString() ?? "";
            if (reader.ReadBoolean())
                SkipOptionIdRangeCollection(reader); // cloaked option-ID ranges, not needed here
        }

        string deviceType = reader.ReadString() ?? "";
        string deviceVersion = reader.ReadString() ?? "";
        ushort deviceTypeId = reader.ReadUInt16();
        byte deviceVersionId = reader.ReadByte();
        string deviceProtocol = reader.ReadString() ?? "";

        reader.ReadUInt32(); // receive buffer size
        reader.ReadUInt32(); // transmit buffer size
        SkipDeviceDelays(reader);

        var settings = reader.ReadStringDictionary();

        return new DlsDevice
        {
            DeviceVariant = deviceVariant,
            DeviceType = deviceType,
            DeviceVersion = deviceVersion,
            DeviceTypeId = deviceTypeId,
            DeviceVersionId = deviceVersionId,
            DeviceProtocol = deviceProtocol,
            Settings = settings,
        };
    }

    // OptionIDRangeCollection: an optimized count then that many OptionIDRanges, each 11
    // optimized UInt16s. Consumed only to advance past the cloaked-range block.
    private static void SkipOptionIdRangeCollection(FastSerializationReader reader)
    {
        int count = reader.ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
            for (int field = 0; field < 11; field++)
                reader.ReadOptimizedUInt16();
    }

    // DeviceDelays: a length byte, four UInt16 delays, and a flags byte.
    private static void SkipDeviceDelays(FastSerializationReader reader)
    {
        reader.ReadByte();
        reader.ReadUInt16();
        reader.ReadUInt16();
        reader.ReadUInt16();
        reader.ReadUInt16();
        reader.ReadByte();
    }
}
