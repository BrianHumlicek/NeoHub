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

using System.Linq;
using System.Text;

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The fixed DLSProNet <b>short-legacy</b> SectionNumberID command codes (DSC
/// <c>SectionNumberIDInstructionBuilder</c> over <c>ShortLegacyInstructionHelper</c>). A short-legacy
/// device always addresses section-number reads/writes with these, whatever a version&gt;=7 option-map
/// archive stores — those archive values are the <i>networked</i> (GS) builder's command codes and are
/// wrong for a short-legacy panel, which answers upload command 0xF1 with a 0xF1 data response and NACKs
/// anything else. These equal <see cref="DlsOptionMapReader"/>'s pre-version-7 defaults, confirmed
/// byte-for-byte against captured DLS panel traffic (read request <c>..-F1-..</c>, reply <c>..-F1-..</c>).
/// </summary>
public static class ShortLegacySectionCommands
{
    /// <summary>Section-number read ("upload") command (241).</summary>
    public const ushort Upload = 0x00F1;

    /// <summary>Section-number write ("download") command (242).</summary>
    public const ushort Download = 0x00F2;

    /// <summary>Command the panel answers an upload with (241 — same as the request).</summary>
    public const ushort DataResponse = 0x00F1;

    /// <summary>"Is default" query command (243).</summary>
    public const ushort IsDefault = 0x00F3;

    /// <summary>"Reset to default" command (244).</summary>
    public const ushort ResetToDefault = 0x00F4;

    /// <summary>Command the panel answers an "is default" query with (243).</summary>
    public const ushort IsDefaultResponse = 0x00F3;
}

/// <summary>
/// Identity of a panel option, as the DLS option map keys it. A flags byte in the serialized
/// form decides which of the optional parts are present; absent parts are null here.
/// </summary>
public sealed record OptionId
{
    public required ushort CategoryId { get; init; }
    public ushort? CategoryIndex { get; init; }
    public required ushort TypeId { get; init; }
    public ushort? TypeIndex { get; init; }
    public ushort? Type2Id { get; init; }
    public ushort? Type2Index { get; init; }
    public ushort? PartitionIndex { get; init; }
}

/// <summary>
/// One section an option occupies: its section number(s) and placement, how many response
/// bytes it returns (<see cref="Length"/>), and, for a masked option, the per-byte bit mask.
/// This is the catalog's description of a section, distinct from the on-wire
/// <see cref="SectionNumberIdRange"/>.
/// </summary>
public sealed record MappedSection
{
    public required IReadOnlyList<ushort> SectionNumbers { get; init; }

    /// <summary>1-based index into a repeated section; 0 when unused.</summary>
    public byte Index { get; init; }

    /// <summary>Module number, already masked to its low 7 bits.</summary>
    public byte ModuleNumber { get; init; }

    public bool Virtual { get; init; }

    /// <summary>Per-sub-section lengths carried by the section id; often empty.</summary>
    public IReadOnlyList<byte> SubSectionLengths { get; init; } = Array.Empty<byte>();

    /// <summary>Total response bytes for this section (the map's own length byte).</summary>
    public required byte Length { get; init; }

    /// <summary>Per-byte bit mask for a masked option; null when the whole byte is used.</summary>
    public IReadOnlyList<byte>? Mask { get; init; }

    /// <summary>
    /// The on-wire section-number range for this section. A section is a single section-number
    /// ID (<see cref="SectionNumberIdRange.SectionNumberCount"/> == 1); its multi-part section
    /// numbers become the range's section-number list.
    /// </summary>
    public SectionNumberIdRange ToWireRange() => new SectionNumberIdRange
    {
        SectionNumbers = SectionNumbers,
        ModuleNumber = ModuleNumber,
        Index = Index,
        SectionNumberCount = 1,
        Virtual = Virtual,
    };

    /// <summary>
    /// The mask to apply on a write, or null when no mask payload is needed. An absent catalog
    /// mask, or one whose every byte is 0xFF (all bits used), needs no mask — matching the DLS
    /// client's "all bits used" check.
    /// </summary>
    public IReadOnlyList<byte>? EffectiveMask =>
        Mask is not null && Mask.Any(b => b != 0xFF) ? Mask : null;
}

/// <summary>An option and the ordered sections it maps to.</summary>
public sealed record OptionSectionMap
{
    public required OptionId Option { get; init; }
    public required IReadOnlyList<MappedSection> Sections { get; init; }
}

/// <summary>
/// A parsed DLS option-ID/section-number map: the section-number command codes and the
/// option-to-section mappings, read from the device's serialized map archive. These are the
/// catalog facts the section-number read/write layer needs — which sections an option occupies,
/// each section's length and mask, and the upload/download command codes to use.
/// </summary>
public sealed class DlsOptionMap
{
    public required ushort UploadCommand { get; init; }
    public required ushort DownloadCommand { get; init; }
    public required ushort DataResponseCommand { get; init; }
    public required ushort IsDefaultCommand { get; init; }
    public required ushort ResetToDefaultCommand { get; init; }
    public required ushort IsDefaultResponseCommand { get; init; }
    public required IReadOnlyList<OptionSectionMap> Options { get; init; }

    /// <summary>Parse a DLS section-number option-map archive (a <c>.sec.bin</c>).</summary>
    public static DlsOptionMap Parse(byte[] data) => DlsOptionMapReader.Parse(data);
}

/// <summary>
/// Reads a DLS option-map archive (a <see cref="FastSerializationReader"/> blob) into a
/// <see cref="DlsOptionMap"/>. Re-expresses the DLS client's OptionIDSectionNumberMap
/// deserialization, reading only as far as the option-to-section maps — the command codes and
/// mappings — and leaving the trailing transform/group/override sections (which the read/write
/// path does not need) unparsed.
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
        for (int i = 0; i < mapCount; i++)
            options[i] = ReadOptionMap(reader);

        return new DlsOptionMap
        {
            UploadCommand = upload,
            DownloadCommand = download,
            DataResponseCommand = dataResponse,
            IsDefaultCommand = isDefault,
            ResetToDefaultCommand = resetToDefault,
            IsDefaultResponseCommand = isDefaultResponse,
            Options = options,
        };
    }

    private static OptionSectionMap ReadOptionMap(FastSerializationReader reader)
    {
        var kind = (MapKind)reader.ReadByte();

        var option = ReadOptionId(reader);

        int sectionCount = reader.ReadOptimizedInt32();
        var sections = new SectionDraft[sectionCount];
        for (int i = 0; i < sectionCount; i++)
            sections[i] = ReadSection(reader);

        _ = reader.ReadBoolean(); // hidden flag (not needed by the read/write path)

        // Masked and transform-masked maps follow with one per-section byte mask list;
        // transform-masked reads no additional bytes beyond the masks.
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
