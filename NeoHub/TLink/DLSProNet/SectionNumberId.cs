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

namespace DSC.TLink.DLSProNet;

/// <summary>
/// Flags byte that leads every serialized <see cref="SectionNumberIdRange"/>.
/// Re-expresses DSC's SectionNumberIDRangeFlags.
/// </summary>
[Flags]
public enum SectionNumberIdRangeFlags : byte
{
    None = 0,
    /// <summary>An index byte (sub-record selector) follows the section numbers.</summary>
    IndexIsUsed = 0x01,
    /// <summary>A sub-section-count byte follows (consecutive section IDs in the range).</summary>
    CountIsUsed = 0x02,
    /// <summary>A module-number byte precedes the section numbers.</summary>
    ModuleNumberIsUsed = 0x04,
    /// <summary>The section number is virtual (synthesized), not a real panel section.</summary>
    VirtualSectionNumber = 0x08,
    /// <summary>
    /// Three-bit field (bits 4-6) holding (number of section numbers in this ID - 1);
    /// a plain single-section read leaves it zero.
    /// </summary>
    SubSectionCount = 0x70,
    /// <summary>
    /// Set by the writer (not by <see cref="SectionNumberIdRange.GetByteValue"/>) when the
    /// following value payload interleaves per-byte bit masks. It does not change the size
    /// of the range descriptor itself.
    /// </summary>
    MaskIsUsed = 0x80,
}

/// <summary>
/// One section-number range: the panel-side addressing unit for the DLSProNet
/// "section number ID" instruction family (read / write / is-default / reset, and the
/// continuous-update stream). A range names one or more section numbers plus an optional
/// module number, a 1-based <see cref="Index"/> (sub-record selector), and a
/// <see cref="SectionNumberCount"/> of consecutive IDs it stands for.
///
/// This is a byte-exact re-expression of DSC's SectionNumberIDRange.GetByteValue /
/// SetByteValue / GetByteArraySizeFromFlags. It is pure wire grammar and carries no
/// option semantics; which option maps to which section number comes from the device's
/// option-ID/section-number catalog, supplied by the service layer.
///
/// Wire layout (all multi-byte fields big-endian):
/// <code>
///   [flags] [moduleNumber?] [sectionNumber hi,lo] x N [index-1?] [count?]
/// </code>
/// where N = ((flags &amp; SubSectionCount) >> 4) + 1. The module byte (when present)
/// precedes the section numbers; the index and count bytes (when present) follow them.
/// On the wire the index is stored as (Index - 1); this type exposes the 1-based value.
/// </summary>
public sealed record SectionNumberIdRange
{
    /// <summary>The section number(s) that make up this ID; at least one, at most eight.</summary>
    public required IReadOnlyList<ushort> SectionNumbers { get; init; }

    /// <summary>Module number (0x00..0x7F). Zero means no module byte is emitted.</summary>
    public byte ModuleNumber { get; init; }

    /// <summary>
    /// 1-based sub-record index. Zero means "not used" (no index byte on the wire).
    /// A non-zero value is emitted as (Index - 1).
    /// </summary>
    public byte Index { get; init; }

    /// <summary>
    /// Number of consecutive section IDs this range represents. Values greater than one
    /// emit a count byte; the default of one emits none.
    /// </summary>
    public byte SectionNumberCount { get; init; } = 1;

    /// <summary>Whether this is a virtual (synthesized) section number.</summary>
    public bool Virtual { get; init; }

    /// <summary>
    /// Serialize this range to its wire bytes. Byte-exact port of
    /// SectionNumberIDRange.GetByteValue. The <see cref="SectionNumberIdRangeFlags.MaskIsUsed"/>
    /// bit is never set here; the write path sets it on the returned flags byte when it
    /// appends a mask payload.
    /// </summary>
    public byte[] GetByteValue()
    {
        if (SectionNumbers is null || SectionNumbers.Count == 0)
            throw new InvalidOperationException("A section number range must contain at least one section number.");
        if (SectionNumbers.Count > 8)
            throw new InvalidOperationException("A section number range holds at most eight section numbers (SubSectionCount is a 3-bit field).");

        var bytes = new List<byte> { 0 }; // flags placeholder at index 0
        byte flags = 0;

        if (ModuleNumber != 0)
        {
            flags |= (byte)SectionNumberIdRangeFlags.ModuleNumberIsUsed;
            bytes.Add(ModuleNumber);
        }

        if (SectionNumbers.Count > 1)
            flags |= (byte)((SectionNumbers.Count - 1 << 4) & (int)SectionNumberIdRangeFlags.SubSectionCount);

        foreach (ushort sectionNumber in SectionNumbers)
        {
            bytes.Add((byte)(sectionNumber >> 8));
            bytes.Add((byte)(sectionNumber & 0xFF));
        }

        if (Index != 0)
        {
            flags |= (byte)SectionNumberIdRangeFlags.IndexIsUsed;
            bytes.Add((byte)(Index - 1));
        }

        if (SectionNumberCount > 1)
        {
            flags |= (byte)SectionNumberIdRangeFlags.CountIsUsed;
            bytes.Add(SectionNumberCount);
        }

        if (Virtual)
            flags |= (byte)SectionNumberIdRangeFlags.VirtualSectionNumber;

        bytes[0] = flags;
        return bytes.ToArray();
    }

    /// <summary>
    /// How many bytes a range serialized with this flags byte occupies, including the flags
    /// byte itself. Port of SectionNumberIDRange.GetByteArraySizeFromFlags; the
    /// <see cref="SectionNumberIdRangeFlags.MaskIsUsed"/> bit does not affect the size.
    /// </summary>
    public static int ByteArraySizeFromFlags(byte flags)
    {
        int size = 3; // flags + one section number (hi,lo)
        if ((flags & (byte)SectionNumberIdRangeFlags.ModuleNumberIsUsed) != 0)
            size++;
        int extraSections = (flags & (byte)SectionNumberIdRangeFlags.SubSectionCount) >> 4;
        size += extraSections * 2;
        if ((flags & (byte)SectionNumberIdRangeFlags.IndexIsUsed) != 0)
            size++;
        if ((flags & (byte)SectionNumberIdRangeFlags.CountIsUsed) != 0)
            size++;
        return size;
    }

    /// <summary>
    /// Parse exactly one range descriptor from the start of <paramref name="bytes"/>.
    /// Port of SectionNumberIDRange.SetByteValue. Any <see cref="SectionNumberIdRangeFlags.MaskIsUsed"/>
    /// bit is ignored for descriptor parsing (it governs the separate value payload).
    /// </summary>
    public static SectionNumberIdRange FromByteValue(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3)
            throw new ArgumentException("A section number range is at least three bytes.", nameof(bytes));

        byte flags = bytes[0];
        int size = ByteArraySizeFromFlags(flags);
        if (bytes.Length < size)
            throw new ArgumentException($"Flags 0x{flags:X2} require {size} bytes but only {bytes.Length} are available.", nameof(bytes));

        int offset = 1;
        byte moduleNumber = 0;
        if ((flags & (byte)SectionNumberIdRangeFlags.ModuleNumberIsUsed) != 0)
            moduleNumber = bytes[offset++];

        int sectionCount = ((flags & (byte)SectionNumberIdRangeFlags.SubSectionCount) >> 4) + 1;
        var sectionNumbers = new ushort[sectionCount];
        for (int i = 0; i < sectionCount; i++)
        {
            sectionNumbers[i] = (ushort)(bytes[offset] << 8 | bytes[offset + 1]);
            offset += 2;
        }

        byte index = 0;
        if ((flags & (byte)SectionNumberIdRangeFlags.IndexIsUsed) != 0)
            index = (byte)(bytes[offset++] + 1);

        byte count = 1;
        if ((flags & (byte)SectionNumberIdRangeFlags.CountIsUsed) != 0)
            count = bytes[offset++];

        bool isVirtual = (flags & (byte)SectionNumberIdRangeFlags.VirtualSectionNumber) != 0;

        return new SectionNumberIdRange
        {
            SectionNumbers = sectionNumbers,
            ModuleNumber = moduleNumber,
            Index = index,
            SectionNumberCount = count,
            Virtual = isVirtual,
        };
    }

    /// <summary>Serialized size of this range in bytes.</summary>
    public int ByteArraySize => ByteArraySizeFromFlags(GetByteValue()[0]);
}

/// <summary>
/// An ordered collection of <see cref="SectionNumberIdRange"/>. Its wire form is simply the
/// ranges' bytes concatenated (no prefix); on decode, each range's length is recovered from
/// its own leading flags byte. This is the data payload of the DLSProNet section-number
/// read request (command and response-command come from the device catalog and are applied
/// by <see cref="DLSProNetInstruction"/>). Byte-exact re-expression of
/// SectionNumberIDRangeCollection.GetByteValue / SetByteValue.
/// </summary>
public sealed class SectionNumberIdRangeCollection
{
    public IReadOnlyList<SectionNumberIdRange> Ranges { get; }

    public SectionNumberIdRangeCollection(IReadOnlyList<SectionNumberIdRange> ranges)
    {
        if (ranges is null || ranges.Count == 0)
            throw new ArgumentException("At least one range is required.", nameof(ranges));
        Ranges = ranges;
    }

    /// <summary>Concatenate every range's wire bytes.</summary>
    public byte[] GetByteValue()
    {
        var bytes = new List<byte>();
        foreach (var range in Ranges)
            bytes.AddRange(range.GetByteValue());
        return bytes.ToArray();
    }

    /// <summary>Total serialized size in bytes.</summary>
    public int ByteArraySize
    {
        get
        {
            int size = 0;
            foreach (var range in Ranges)
                size += range.ByteArraySize;
            return size;
        }
    }

    /// <summary>
    /// Parse a concatenation of range descriptors, walking each range's length from its
    /// flags byte. Throws if the bytes do not partition cleanly into ranges.
    /// </summary>
    public static SectionNumberIdRangeCollection FromByteValue(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 3)
            throw new ArgumentException("Minimum collection length is three bytes.", nameof(bytes));

        var ranges = new List<SectionNumberIdRange>();
        int offset = 0;
        while (offset < bytes.Length)
        {
            int size = SectionNumberIdRange.ByteArraySizeFromFlags(bytes[offset]);
            if (offset + size > bytes.Length)
                throw new ArgumentException("Trailing bytes do not form a complete range.", nameof(bytes));
            ranges.Add(SectionNumberIdRange.FromByteValue(bytes.Slice(offset, size)));
            offset += size;
        }
        return new SectionNumberIdRangeCollection(ranges);
    }
}
