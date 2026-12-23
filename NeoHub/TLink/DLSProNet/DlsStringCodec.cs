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

using System.Globalization;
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

    /// <summary>What fills an unused text field, NUL included; null when unknown.</summary>
    public char? Pad { get; init; }

    /// <summary>Whether the padding goes before the text rather than after it.</summary>
    public bool PadLeft { get; init; }

    /// <summary>The text always fills its field: nothing is padded or trimmed.</summary>
    public bool FixedLength { get; init; }

    /// <summary>A fixed-length BCD text has an odd number of digits, so one digit of the field is padding.</summary>
    public bool OddLength { get; init; }

    /// <summary>A plain code-page encoding (the common string case).</summary>
    public static DlsStringEncoding ForCodePage(int codePage) =>
        new() { Kind = DlsEncodingKind.CodePage, CodePage = codePage };
}

/// <summary>
/// Decodes/encodes a string option's value to and from its raw section bytes, per its
/// <see cref="DlsStringEncoding"/>. Re-expresses the DLS client's string-option encoders
/// (code pages, packed BCD, IPv4, number-as-text, and the DSC-specific tables). Decode returns false
/// where a kind's data was not captured. Encode covers the kinds an installer can set; the version
/// kinds and the special tables are display-only.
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
                text = enc.Pad is null ? DecodeBcd(bytes) : Unpad(Convert.ToHexString(bytes), enc);
                return true;

            case DlsEncodingKind.FirmwareHex:
                if (bytes.Length != 4) return false;
                text = $"{bytes[0]}.{TwoDigits(bytes[1], "D2")}.{TwoDigits(bytes[2], "D2")}.{TwoDigits(bytes[3], "D2")}";
                return true;

            case DlsEncodingKind.FirmwareBcd:
                if (bytes.Length != 4) return false;
                text = $"{bytes[0]:X}.{TwoDigits(bytes[1], "X2")}.{TwoDigits(bytes[2], "X2")}.{TwoDigits(bytes[3], "X2")}";
                return true;

            case DlsEncodingKind.HardwareBcd:
                if (bytes.Length != 2) return false;
                text = bytes[0] == 0 && bytes[1] == 0 ? "0000" : $"UA{(bytes[0] << 8) | bytes[1]:X}";
                return true;

            case DlsEncodingKind.CodePage:
                return TryDecodeCodePage(bytes, enc, out text);

            case DlsEncodingKind.DscUnicode:
                return TryDecodeDscUnicode(bytes, enc, out text);

            case DlsEncodingKind.Number:
            case DlsEncodingKind.LookupNumber:
                return TryDecodeNumber(bytes, enc, out text);

            case DlsEncodingKind.DscSpecial:
                return TryDecodeSpecial(bytes, enc, out text);

            case DlsEncodingKind.Mixed:
                return TryDecodeMixed(bytes, enc, out text);

            default:
                return false;
        }

        static string TwoDigits(byte b, string format) => b == 0 ? "0" : b.ToString(format);
    }

    /// <summary>
    /// The <paramref name="length"/> bytes that store <paramref name="text"/>, padded as the option
    /// asks, or null when the text does not fit or has a character the encoding cannot store.
    /// </summary>
    public static byte[]? Encode(string text, DlsStringEncoding enc, int length)
    {
        if (text is null || enc is null) return null;
        var bytes = enc.Kind switch
        {
            DlsEncodingKind.IPv4 => EncodeIPv4(text),
            DlsEncodingKind.Bcd => EncodeBcd(text, enc, length),
            DlsEncodingKind.CodePage => EncodeText(CodePageOf(enc), text, ' ', enc, length),
            DlsEncodingKind.DscUnicode => EncodeText(Encoding.Unicode, text, ' ', enc, length),
            DlsEncodingKind.Number => EncodeNumber(text, enc),
            DlsEncodingKind.LookupNumber => EncodeLookup(text, enc),
            _ => null,
        };
        return bytes?.Length == length ? bytes : null;
    }

    /// <summary>Longest text a field of <paramref name="length"/> bytes holds; null when that is not a simple count.</summary>
    public static int? MaxChars(DlsStringEncoding enc, int length) => enc.Kind switch
    {
        DlsEncodingKind.CodePage => length,
        DlsEncodingKind.DscUnicode => length / 2,
        DlsEncodingKind.Bcd => length * 2 - (enc.FixedLength && enc.OddLength ? 1 : 0),
        _ => null,
    };

    /// <summary>Whether <see cref="Encode"/> supports this encoding (so the UI can offer a typed field).</summary>
    public static bool CanEncode(DlsStringEncoding? enc) => enc?.Kind is
        DlsEncodingKind.IPv4 or DlsEncodingKind.Bcd or DlsEncodingKind.CodePage
        or DlsEncodingKind.DscUnicode or DlsEncodingKind.Number or DlsEncodingKind.LookupNumber;

    // ---- padding -------------------------------------------------------------------------

    private static string Unpad(string text, DlsStringEncoding enc)
    {
        if (enc.FixedLength)
        {
            if (enc.Kind != DlsEncodingKind.Bcd || !enc.OddLength || text.Length == 0) return text;
            return enc.PadLeft ? text[1..] : text[..^1];
        }
        int end = text.IndexOf('\0');
        if (end >= 0) text = text[..end];
        return enc.PadLeft ? text.TrimStart(enc.Pad!.Value) : text.TrimEnd(enc.Pad!.Value);
    }

    // To a field of `width` characters, or null when the text is too long, or too short for a fixed one.
    private static string? PadTo(string text, char pad, DlsStringEncoding enc, int width)
    {
        if (text.Length > width || (enc.FixedLength && text.Length != width)) return null;
        return enc.PadLeft ? text.PadLeft(width, pad) : text.PadRight(width, pad);
    }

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

    // Some options pad with a character that is not a digit; their text has to fill the field.
    private static byte[]? EncodeBcd(string text, DlsStringEncoding enc, int length)
    {
        char pad = enc.Pad ?? 'F';
        if (enc.FixedLength && enc.OddLength && text.Length == length * 2 - 1)
            text = enc.PadLeft ? pad + text : text + pad;
        var digits = PadTo(text, pad, enc, length * 2);
        return digits is not null && digits.All(char.IsAsciiHexDigit) ? Convert.FromHexString(digits) : null;
    }

    // ---- code page -----------------------------------------------------------------------

    // Null when the code page is not available (no provider registered).
    private static Encoding? CodePageOf(DlsStringEncoding enc)
    {
        int codePage = enc.CodePage ?? 20127; // US-ASCII
        try { return codePage is 20127 or 0 ? Encoding.ASCII : Encoding.GetEncoding(codePage); }
        catch (ArgumentException) { return null; }
        catch (NotSupportedException) { return null; }
    }

    private static bool TryDecodeCodePage(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = CodePageOf(enc)?.GetString(bytes)!;
        if (text is null) { text = ""; return false; }
        text = enc.Pad is null ? text.Trim('\0', ' ') : Unpad(text, enc);
        return true;
    }

    private static byte[]? EncodeText(Encoding? encoding, string text, char defaultPad, DlsStringEncoding enc, int length)
    {
        if (encoding is null) return null;
        int charSize = encoding.GetByteCount(" ");
        if (length % charSize != 0 || PadTo(text, enc.Pad ?? defaultPad, enc, length / charSize) is not { } field) return null;
        var bytes = encoding.GetBytes(field);
        return encoding.GetString(bytes) == field ? bytes : null; // a character it cannot store comes back as '?'
    }

    // ---- DSC unicode ---------------------------------------------------------------------

    // UTF-16 little-endian, confirmed against real HS-panel label reads (e.g. 5A 00 6F 00 = "Zo…").
    // A blank position can also read back as FF FF.
    private static bool TryDecodeDscUnicode(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (bytes.Length % 2 != 0) return false;
        text = Encoding.Unicode.GetString(bytes).Replace('\uffff', ' ');
        text = enc.Pad is null ? text.Trim('\0', ' ') : Unpad(text, enc);
        return true;
    }

    // ---- number / lookup -----------------------------------------------------------------

    private static bool TryDecodeNumber(byte[] bytes, DlsStringEncoding enc, out string text)
    {
        text = "";
        if (enc.NumberType is not { } nt) return false;
        if (!DlsValueCodec.TryDecode(bytes, nt, out var value)) return false;

        if (enc.Kind == DlsEncodingKind.LookupNumber)
        {
            if (value is < int.MinValue or > int.MaxValue || enc.Lookup?.TryGetValue((int)value, out var label) != true)
                return false;
            text = label!;
            return true;
        }

        text = value.ToString(enc.NumberFormat, CultureInfo.InvariantCulture);
        return true;
    }

    private static byte[]? EncodeNumber(string text, DlsStringEncoding enc)
    {
        if (enc.NumberType is not { } type) return null;
        var style = (NumberStyles)(enc.NumberStyle ?? (int)NumberStyles.Integer);
        return long.TryParse(text, style, CultureInfo.InvariantCulture, out var value)
            ? DlsValueCodec.EncodeExact(value, type) : null;
    }

    private static byte[]? EncodeLookup(string text, DlsStringEncoding enc)
    {
        if (enc.NumberType is not { } type || enc.Lookup is not { } lookup) return null;
        foreach (var (value, label) in lookup.OrderBy(kv => kv.Key))
            if (label == text) return DlsValueCodec.EncodeExact(value, type);
        return null;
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
