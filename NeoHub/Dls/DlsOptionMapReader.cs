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
/// Reads a DLS option-map archive (a <see cref="FastSerializationReader"/> blob) into a
/// <see cref="DlsOptionMap"/>. Re-expresses the DLS client's OptionIDSectionNumberMap
/// deserialization, reading the command codes, the option-to-section maps and the value transforms,
/// and leaving the trailing group/override sections (which the read/write path does not need) unparsed. Parsing a DLS install file, so it lives in the DLS reader
/// assembly; it produces the wire-vocabulary <see cref="DlsOptionMap"/> defined in DSC.TLink.
/// </summary>
internal static class DlsOptionMapReader
{
    private enum MapKind : byte
    {
        Plain = 0,
        Masked = 1,
        TransformMasked = 2,
    }

    public static DlsOptionMap Parse(byte[] data)
    {
        var reader = new FastSerializationReader(data);

        ushort version = reader.ReadUInt16();
        reader.SerializationVersion = version;
        reader.SerializationFileVersion = Encoding.ASCII.GetString(reader.ReadByteArray() ?? Array.Empty<byte>());

        // Defaults match the DLS client when the file predates these fields.
        ushort upload = 241, download = 242, dataResponse = 241;
        ushort isDefault = 243, resetToDefault = 244, isDefaultResponse = 243;

        if (version >= 7)
        {
            upload = reader.ReadUInt16();
            download = reader.ReadUInt16();
            dataResponse = reader.ReadUInt16();
        }
        if (version >= 10)
        {
            isDefault = reader.ReadUInt16();
            resetToDefault = reader.ReadUInt16();
            isDefaultResponse = reader.ReadUInt16();
        }

        int mapCount = reader.ReadOptimizedInt32();
        var options = new OptionSectionMap[mapCount];
        var transformed = new List<int>(); // option indexes, in the order the transform table refers to them
        for (int i = 0; i < mapCount; i++)
        {
            options[i] = ReadOptionMap(reader, out var kind);
            if (kind == MapKind.TransformMasked) transformed.Add(i);
        }

        string prefix = "";
        if (version >= 3)
        {
            var transforms = new DlsByteTransform[reader.ReadOptimizedInt32()];
            for (int i = 0; i < transforms.Length; i++)
                transforms[i] = ReadTransform(reader);

            int assignments = reader.ReadOptimizedInt32();
            for (int i = 0; i < assignments; i++)
            {
                int option = transformed[reader.ReadOptimizedInt32()];
                var steps = reader.ReadList<int>() ?? new List<int>();
                options[option] = options[option] with { Transforms = steps.Select(t => transforms[t]).ToArray() };
            }
            prefix = reader.ReadString() ?? "";
        }

        return new DlsOptionMap
        {
            UploadCommand = upload,
            DownloadCommand = download,
            DataResponseCommand = dataResponse,
            IsDefaultCommand = isDefault,
            ResetToDefaultCommand = resetToDefault,
            IsDefaultResponseCommand = isDefaultResponse,
            Options = options,
            SectionNumberPrefix = prefix,
        };
    }

    private static DlsByteTransform ReadTransform(FastSerializationReader reader)
    {
        var kind = (DlsByteTransformKind)reader.ReadByte();
        switch (kind)
        {
            case DlsByteTransformKind.Bits:
            {
                var bits = new ushort[reader.ReadOptimizedInt32()];
                for (int i = 0; i < bits.Length; i++) bits[i] = reader.ReadUInt16();
                return new DlsByteTransform { Kind = kind, BitIndexes = bits };
            }
            case DlsByteTransformKind.Substitute:
                return new DlsByteTransform { Kind = kind, From = new[] { ReadBytes() }, To = new[] { ReadBytes() } };
            case DlsByteTransformKind.Bytes:
                return new DlsByteTransform { Kind = kind, From = ReadRows(), To = ReadRows() };
            default:
                throw new NotSupportedException($"Unknown option-map transform {kind}.");
        }

        byte[] ReadBytes() => reader.ReadBytes(reader.ReadOptimizedInt32());

        IReadOnlyList<byte>[] ReadRows()
        {
            var rows = new IReadOnlyList<byte>[reader.ReadOptimizedInt32()];
            for (int i = 0; i < rows.Length; i++) rows[i] = reader.ReadList<byte>() ?? new List<byte>();
            return rows;
        }
    }

    private static OptionSectionMap ReadOptionMap(FastSerializationReader reader, out MapKind kind)
    {
        kind = (MapKind)reader.ReadByte();

        var option = ReadOptionId(reader);

        int sectionCount = reader.ReadOptimizedInt32();
        var sections = new SectionDraft[sectionCount];
        for (int i = 0; i < sectionCount; i++)
            sections[i] = ReadSection(reader);

        _ = reader.ReadBoolean(); // hidden flag (not needed by the read/write path)

        // Masked and transform-masked maps follow with one per-section byte mask list;
        // a transform-masked map's transforms are assigned after all the maps.
        IReadOnlyList<byte>?[] masks = new IReadOnlyList<byte>?[sectionCount];
        if (kind is MapKind.Masked or MapKind.TransformMasked)
        {
            for (int i = 0; i < sectionCount; i++)
                masks[i] = reader.ReadList<byte>();
        }

        var mapped = new MappedSection[sectionCount];
        for (int i = 0; i < sectionCount; i++)
        {
            var d = sections[i];
            mapped[i] = new MappedSection
            {
                SectionNumbers = d.SectionNumbers,
                Index = d.Index,
                ModuleNumber = d.ModuleNumber,
                Virtual = d.Virtual,
                SubSectionLengths = d.SubSectionLengths,
                Length = d.Length,
                Mask = masks[i],
            };
        }

        return new OptionSectionMap { Option = option, Sections = mapped };
    }

    // Shared with the .com.vin option-graph reader (DlsDeviceOptionsReader): the option graph and
    // the section-number map store OptionId with the identical flags-byte layout, so they join by
    // OptionId. One source of truth keeps the two readers byte-identical.
    internal static OptionId ReadOptionId(FastSerializationReader reader)
    {
        byte flags = reader.ReadByte();
        ushort categoryId = reader.ReadOptimizedUInt16();
        ushort? categoryIndex = (flags & 0x01) != 0 ? reader.ReadOptimizedUInt16() : null;
        ushort typeId = reader.ReadOptimizedUInt16();
        ushort? typeIndex = (flags & 0x04) != 0 ? reader.ReadOptimizedUInt16() : null;

        ushort? type2Id = null, type2Index = null;
        if ((flags & 0x10) != 0)
        {
            type2Id = reader.ReadOptimizedUInt16();
            type2Index = reader.ReadOptimizedUInt16();
        }

        ushort? partitionIndex = (flags & 0x40) != 0 ? reader.ReadOptimizedUInt16() : null;

        return new OptionId
        {
            CategoryId = categoryId,
            CategoryIndex = categoryIndex,
            TypeId = typeId,
            TypeIndex = typeIndex,
            Type2Id = type2Id,
            Type2Index = type2Index,
            PartitionIndex = partitionIndex,
        };
    }

    private static SectionDraft ReadSection(FastSerializationReader reader)
    {
        // SectionNumberID: numbers, index, module (0x80 = virtual), sub-section lengths.
        var sectionNumbers = reader.ReadList<ushort>() ?? new List<ushort>();
        byte index = reader.ReadByte();
        byte moduleRaw = reader.ReadByte();
        var subLengths = reader.ReadList<byte>() ?? new List<byte>();

        byte length = reader.ReadByte(); // SectionNumberMap length

        return new SectionDraft(
            sectionNumbers,
            index,
            (byte)(moduleRaw & 0x7F),
            (moduleRaw & 0x80) != 0,
            subLengths,
            length);
    }

    private readonly record struct SectionDraft(
        IReadOnlyList<ushort> SectionNumbers,
        byte Index,
        byte ModuleNumber,
        bool Virtual,
        IReadOnlyList<byte> SubSectionLengths,
        byte Length);
}
