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


using System.Collections;

namespace DSC.TLink.DLSProNet;

/// <summary>The kind of a <see cref="DlsByteTransform"/>; values match the option-map archive.</summary>
public enum DlsByteTransformKind : byte
{
    /// <summary>Moves value bit <c>i</c> to section bit <c>BitIndexes[i]</c>.</summary>
    Bits = 0,
    /// <summary>Replaces each byte found in <c>From</c> with the byte at the same place in <c>To</c>.</summary>
    Substitute = 1,
    /// <summary>Replaces a whole byte string found in <c>From</c> with its counterpart in <c>To</c>.</summary>
    Bytes = 2,
}

/// <summary>
/// A step between an option's value and the bytes stored in its sections, from the option map. Nearly
/// every selection option has one: the value naming a choice is an index, and the panel stores another code.
/// </summary>
public sealed record DlsByteTransform
{
    public required DlsByteTransformKind Kind { get; init; }

    /// <summary>For <see cref="DlsByteTransformKind.Bits"/>: the section bit each value bit goes to.</summary>
    public IReadOnlyList<ushort> BitIndexes { get; init; } = Array.Empty<ushort>();

    /// <summary>Value side of the table. A substitution has one row; a byte-string table has one row per entry.</summary>
    public IReadOnlyList<IReadOnlyList<byte>> From { get; init; } = Array.Empty<IReadOnlyList<byte>>();

    /// <summary>Section side of the table, row for row with <see cref="From"/>.</summary>
    public IReadOnlyList<IReadOnlyList<byte>> To { get; init; } = Array.Empty<IReadOnlyList<byte>>();

    /// <summary>Value bytes to section bytes, or null when a byte-string table has no entry for them.</summary>
    internal byte[]? ToSection(byte[] value) => Kind switch
    {
        DlsByteTransformKind.Substitute => value.Select(b => Substitute(b, From[0], To[0]) ?? b).ToArray(),
        DlsByteTransformKind.Bytes => Lookup(value, From, To),
        _ => MoveBits(value, Enumerable.Range(0, BitIndexes.Count).Select(i => (From: i, To: (int)BitIndexes[i])).ToList()),
    };

    /// <summary>
    /// Section bytes to value bytes, or null when the table has no entry for them. The DLS client
    /// substitutes a default entry there; reporting it as that choice would be wrong, so this does not.
    /// </summary>
    internal byte[]? FromSection(byte[] section)
    {
        switch (Kind)
        {
            case DlsByteTransformKind.Substitute:
                var value = new byte[section.Length];
                for (int i = 0; i < section.Length; i++)
                {
                    if (Substitute(section[i], To[0], From[0]) is not { } b) return null;
                    value[i] = b;
                }
                return value;
            case DlsByteTransformKind.Bytes:
                return Lookup(section, To, From);
            default:
                return MoveBits(section, Enumerable.Range(0, BitIndexes.Count).Select(i => (From: (int)BitIndexes[i], To: i)).ToList());
        }
    }

    /// <summary>Value length for a section side of <paramref name="sectionLength"/> bytes.</summary>
    internal int ValueLength(int sectionLength) => Kind switch
    {
        DlsByteTransformKind.Substitute => sectionLength,
        DlsByteTransformKind.Bytes => From.Count == 0 ? 0 : From[0].Count,
        _ => (BitIndexes.Count + 7) / 8,
    };

    private static byte? Substitute(byte b, IReadOnlyList<byte> from, IReadOnlyList<byte> to)
    {
        for (int i = 0; i < from.Count && i < to.Count; i++)
            if (from[i] == b) return to[i];
        return null;
    }

    private static byte[]? Lookup(byte[] key, IReadOnlyList<IReadOnlyList<byte>> from, IReadOnlyList<IReadOnlyList<byte>> to)
    {
        for (int i = 0; i < from.Count && i < to.Count; i++)
            if (from[i].SequenceEqual(key)) return to[i].ToArray();
        return null;
    }

    private static byte[]? MoveBits(byte[] bytes, List<(int From, int To)> moves)
    {
        if (moves.Count == 0 || moves.Any(m => m.From >= bytes.Length * 8)) return null;
        var source = new BitArray(bytes);
        var result = new byte[moves.Max(m => m.To) / 8 + 1];
        var target = new BitArray(result.Length * 8);
        foreach (var (from, to) in moves)
            target[to] = source[from];
        target.CopyTo(result, 0);
        return result;
    }
}
