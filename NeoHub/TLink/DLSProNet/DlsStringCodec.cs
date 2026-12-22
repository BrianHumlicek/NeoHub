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

namespace DSC.TLink.DLSProNet;

/// <summary>
/// The kind of encoding a string option's value field carries, from the <c>.com.vin</c> option
/// graph's per-string encoding block. Values are NeoHub's own tags (the wire stores an optimized
/// code — 9000..9009 or a plain code-page number — which <c>DlsDeviceOptionsReader</c> maps to this).
/// </summary>
public enum DlsEncodingKind
{
    /// <summary>A .NET code page (ASCII, 1252, …): the default when no 9000-series code applies.</summary>
    CodePage,
    /// <summary>Packed BCD: two nibble digits per byte, high nibble first, 0xF nibble = pad.</summary>
    Bcd,
    /// <summary>Four bytes rendered as a dotted-quad IPv4 address.</summary>
    IPv4,
    /// <summary>DSC's wide-character encoding (UTF-16 little-endian, per real panel reads).</summary>
    DscUnicode,
    /// <summary>A hex-rendered firmware version (raw-hex fallback; no standalone decode).</summary>
    FirmwareHex,
    /// <summary>A BCD-rendered firmware version.</summary>
    FirmwareBcd,
    /// <summary>A BCD-rendered hardware-platform version.</summary>
    HardwareBcd,
    /// <summary>A number formatted as text, decoded with a <see cref="DlsNumberType"/> codec.</summary>
    Number,
    /// <summary>A <see cref="Number"/> whose decoded value maps through a lookup table to a label.</summary>
    LookupNumber,
    /// <summary>A custom byte→char table (parallel byte/char lists).</summary>
    DscSpecial,
    /// <summary>A concatenation of fixed-size segments, each with its own encoding.</summary>
    Mixed,
}

/// <summary>One segment of a <see cref="DlsEncodingKind.Mixed"/> encoding.</summary>
public sealed record DlsMixedSegment(int ByteCount, int CharCount, DlsStringEncoding Encoding);

/// <summary>
/// The encoding of a string option's value field, captured from the <c>.com.vin</c> option graph.
/// Only the fields its <see cref="Kind"/> needs are populated. Wire vocabulary, so it lives in
/// DSC.TLink beside <see cref="DlsValueCodec"/>; the DLS-install reader that produces it lives in the
/// DLS reader assembly. Paired with <see cref="DlsStringCodec"/> to turn section bytes into readable
/// text (and simple kinds back into bytes).
/// </summary>
public sealed record DlsStringEncoding
{
    public required DlsEncodingKind Kind { get; init; }

    /// <summary>The .NET code page, for <see cref="DlsEncodingKind.CodePage"/>.</summary>
    public int? CodePage { get; init; }

    /// <summary>The value codec, for <see cref="DlsEncodingKind.Number"/>/<see cref="DlsEncodingKind.LookupNumber"/>.</summary>
    public DlsNumberType? NumberType { get; init; }

    /// <summary>The DLS "number style" flags (kept verbatim; not interpreted here).</summary>
    public int? NumberStyle { get; init; }

    /// <summary>The DLS number format string (kept verbatim; not interpreted here).</summary>
    public string? NumberFormat { get; init; }

    /// <summary>value → label table, for <see cref="DlsEncodingKind.LookupNumber"/>.</summary>
    public IReadOnlyDictionary<int, string>? Lookup { get; init; }

    /// <summary>The source bytes of the byte→char table, for <see cref="DlsEncodingKind.DscSpecial"/>.</summary>
    public IReadOnlyList<byte>? SpecialBytes { get; init; }

    /// <summary>The target chars of the byte→char table, for <see cref="DlsEncodingKind.DscSpecial"/>.</summary>
    public IReadOnlyList<char>? SpecialChars { get; init; }

    /// <summary>The ordered segments, for <see cref="DlsEncodingKind.Mixed"/>.</summary>
    public IReadOnlyList<DlsMixedSegment>? Mixed { get; init; }

    /// <summary>A plain code-page encoding (the common string case).</summary>
    public static DlsStringEncoding ForCodePage(int codePage) =>
        new() { Kind = DlsEncodingKind.CodePage, CodePage = codePage };
}

/// <summary>
/// Decodes/encodes a string option's value to and from its raw section bytes, per its
/// <see cref="DlsStringEncoding"/>. Re-expresses the DLS client's string-option encoders
/// (code pages, packed BCD, IPv4, number-as-text, and the DSC-specific tables). Decode is
/// additive — the UI keeps the raw hex beside it — so the exotic kinds decode best-effort and
/// fall back to false (hex) where their exact algorithm is not pinned down. Encode is implemented
/// only for the kinds that round-trip unambiguously (code page, IPv4, BCD); other kinds return null
/// so the caller keeps a raw-hex write field.
/// </summary>
public static class DlsStringCodec
{
    public static bool TryDecode(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (bytes is null || enc is null) return false;

        switch (enc.Kind)
        {
            case DlsEncodingKind.IPv4:
                if (bytes.Length != 4) return false;
                text = $"{bytes[0]}.{bytes[1]}.{bytes[2]}.{bytes[3]}";
                return true;

            case DlsEncodingKind.Bcd:
            case DlsEncodingKind.FirmwareBcd:
            case DlsEncodingKind.HardwareBcd:
                text = DecodeBcd(bytes);
                return true;

            case DlsEncodingKind.CodePage:
                return TryDecodeCodePage(bytes, enc.CodePage ?? 20127 /* US-ASCII */, out text);

            case DlsEncodingKind.DscUnicode:
                return TryDecodeDscUnicode(bytes, out text);

            case DlsEncodingKind.Number:
            case DlsEncodingKind.LookupNumber:
                return TryDecodeNumber(bytes, enc, out text);

            case DlsEncodingKind.DscSpecial:
                return TryDecodeSpecial(bytes, enc, out text);

            case DlsEncodingKind.Mixed:
                return TryDecodeMixed(bytes, enc, out text);

            default: // FirmwareHex and anything unforeseen: let the raw hex speak.
                return false;
        }
    }

    public static byte[]? Encode(string text, DlsStringEncoding enc)
    {
        if (text is null || enc is null) return null;
        switch (enc.Kind)
        {
            case DlsEncodingKind.IPv4:
                return EncodeIPv4(text);
            case DlsEncodingKind.Bcd:
            case DlsEncodingKind.FirmwareBcd:
            case DlsEncodingKind.HardwareBcd:
                return EncodeBcd(text);
            case DlsEncodingKind.CodePage:
                return EncodeCodePage(text, enc.CodePage ?? 20127);
            default:
                return null; // exotic kinds: caller keeps the raw-hex write field.
        }
    }

    /// <summary>Whether <see cref="Encode"/> supports this encoding (so the UI can offer a typed field).</summary>
    public static bool CanEncode(DlsStringEncoding? enc) => enc?.Kind is
        DlsEncodingKind.IPv4 or DlsEncodingKind.Bcd or DlsEncodingKind.FirmwareBcd
        or DlsEncodingKind.HardwareBcd or DlsEncodingKind.CodePage;

    // ---- BCD -----------------------------------------------------------------------------

    // Two nibbles per byte, high nibble first; 0xF marks pad and ends the run. Nibbles 0xA–0xE are
    // rendered as their uppercase hex char so the decode is lossless (DSC's BCDEncoding does the same).
    private static string DecodeBcd(byte[] bytes)
    {
        var sb = new StringBuilder(bytes.Length * 2);
        foreach (var b in bytes)
        {
            if (!AppendNibble(sb, (b >> 4) & 0x0F)) break;
            if (!AppendNibble(sb, b & 0x0F)) break;
        }
        return sb.ToString();

        static bool AppendNibble(StringBuilder sb, int nibble)
        {
            if (nibble == 0x0F) return false;          // pad
            sb.Append("0123456789ABCDE"[nibble]);
            return true;
        }
    }

    private static byte[]? EncodeBcd(string text)
    {
        var digits = new List<int>();
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) continue;
            int v = Uri.IsHexDigit(c) ? Convert.ToInt32(c.ToString(), 16) : -1;
            if (v < 0 || v == 0x0F) return null;       // 0xF is reserved for pad
            digits.Add(v);
        }
        var bytes = new List<byte>((digits.Count + 1) / 2);
        for (int i = 0; i < digits.Count; i += 2)
        {
            int hi = digits[i];
            int lo = i + 1 < digits.Count ? digits[i + 1] : 0x0F; // pad the trailing nibble
            bytes.Add((byte)((hi << 4) | lo));
        }
        return bytes.ToArray();
    }

    // ---- code page -----------------------------------------------------------------------

    private static bool TryDecodeCodePage(byte[] bytes, int codePage, out string text)
    {
        text = "";
        try
        {
            var encoding = codePage is 20127 or 0 ? Encoding.ASCII : Encoding.GetEncoding(codePage);
            text = encoding.GetString(bytes).Trim('\0', ' ');
            return true;
        }
        catch (ArgumentException) { return false; }      // code page not available (no provider) → hex
        catch (NotSupportedException) { return false; }
    }

    private static byte[]? EncodeCodePage(string text, int codePage)
    {
        try
        {
            var encoding = codePage is 20127 or 0 ? Encoding.ASCII : Encoding.GetEncoding(codePage);
            return encoding.GetBytes(text);
        }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    // ---- DSC unicode ---------------------------------------------------------------------

    // UTF-16 little-endian, confirmed against real HS-panel label reads (e.g. 5A 00 6F 00 = "Zo…").
    private static bool TryDecodeDscUnicode(byte[] bytes, out string text)
    {
        text = "";
        if (bytes.Length % 2 != 0) return false;
        try
        {
            text = Encoding.Unicode.GetString(bytes).Trim('\0', ' ');
            return true;
        }
        catch (ArgumentException) { return false; }
    }

    // ---- number / lookup -----------------------------------------------------------------

    private static bool TryDecodeNumber(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (enc.NumberType is not { } nt) return false;
        if (!DlsValueCodec.TryDecode(bytes, nt, out var value)) return false;

        if (enc.Kind == DlsEncodingKind.LookupNumber && enc.Lookup is { } lookup
            && value >= int.MinValue && value <= int.MaxValue
            && lookup.TryGetValue((int)value, out var label))
        {
            text = label;
            return true;
        }
        text = value.ToString();
        return true;
    }

    // ---- DSC special byte→char table -----------------------------------------------------

    private static bool TryDecodeSpecial(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (enc.SpecialBytes is not { } map || enc.SpecialChars is not { } chars) return false;

        var sb = new StringBuilder(bytes.Length);
        foreach (var b in bytes)
        {
            int idx = -1;
            for (int i = 0; i < map.Count && i < chars.Count; i++)
                if (map[i] == b) { idx = i; break; }
            if (idx >= 0) sb.Append(chars[idx]);        // unmapped bytes (pad) are dropped
        }
        text = sb.ToString().TrimEnd();
        return true;
    }

    // ---- mixed (fixed-size segments) -----------------------------------------------------

    private static bool TryDecodeMixed(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (enc.Mixed is not { } segments) return false;

        var sb = new StringBuilder();
        int offset = 0;
        foreach (var segment in segments)
        {
            int take = segment.ByteCount > 0 ? Math.Min(segment.ByteCount, bytes.Length - offset)
                                             : bytes.Length - offset;
            if (take <= 0) break;
            var slice = new byte[take];
            Array.Copy(bytes, offset, slice, 0, take);
            offset += take;
            if (TryDecode(slice, segment.Encoding, out var part))
                sb.Append(part);
        }
        text = sb.ToString();
        return true;
    }

    // ---- IPv4 ----------------------------------------------------------------------------

    private static byte[]? EncodeIPv4(string text)
    {
        var parts = text.Split('.');
        if (parts.Length != 4) return null;
        var bytes = new byte[4];
        for (int i = 0; i < 4; i++)
            if (!byte.TryParse(parts[i], out bytes[i])) return null;
        return bytes;
    }
}
