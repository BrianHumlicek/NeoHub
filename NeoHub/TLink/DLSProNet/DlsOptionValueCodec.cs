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

namespace DSC.TLink.DLSProNet;

/// <summary>What sort of control an option's value calls for.</summary>
public enum DlsValueKind
{
    /// <summary>On or off: <c>"true"</c> / <c>"false"</c>.</summary>
    Toggle,
    /// <summary>A whole number, in decimal.</summary>
    Number,
    /// <summary>One of <see cref="DlsOptionValueCodec.Choices"/>.</summary>
    Choice,
    /// <summary>Free text.</summary>
    Text,
    /// <summary><c>yyyy-MM-dd</c>, or empty when not set.</summary>
    Date,
    /// <summary><c>HH:mm</c> or <c>HH:mm:ss</c>, or empty when not set.</summary>
    Time,
    /// <summary><c>yyyy-MM-ddTHH:mm</c>, with <c>:ss</c> when it has seconds, or empty when not set.</summary>
    DateTime,
    /// <summary>Data with no known meaning, as hex: the option is binary, or its type is unknown.</summary>
    Bytes,
}

/// <summary>One choice of a <see cref="DlsValueKind.Choice"/> option.</summary>
public sealed record DlsValueChoice(string Value, string Label);

/// <summary>
/// Converts one option between the section bytes the panel holds and the single text value a person
/// edits, whatever its type: bit masks, transforms, padding and number formats are dealt with here so
/// that nothing above needs to see bytes.
/// </summary>
public sealed class DlsOptionValueCodec
{
    private readonly OptionSectionMap _map;
    private readonly DlsOption? _option;
    private readonly int _length;

    public DlsOptionValueCodec(OptionSectionMap map, DlsOption? option, IReadOnlyList<DlsValueChoice>? choices = null)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _option = option;
        _length = map.ValueLength;
        Kind = KindOf(choices);
        if (Kind == DlsValueKind.Choice)
            Choices = option!.Encoding?.Lookup is { } lookup
                ? lookup.OrderBy(kv => kv.Key).Select(kv => kv.Value).Distinct().Select(l => new DlsValueChoice(l, l)).ToList()
                : choices!;
        // Versions and the like have a readable form but no way back.
        CanWrite = Kind != DlsValueKind.Text || DlsStringCodec.CanEncode(option!.Encoding);
    }

    public DlsValueKind Kind { get; }
    public IReadOnlyList<DlsValueChoice> Choices { get; } = Array.Empty<DlsValueChoice>();
    public bool CanWrite { get; }

    /// <summary>Longest text the value holds, when it is text with a simple limit.</summary>
    public int? MaxChars => Kind == DlsValueKind.Text ? DlsStringCodec.MaxChars(_option!.Encoding!, _length) : null;

    private DlsValueKind KindOf(IReadOnlyList<DlsValueChoice>? choices)
    {
        switch (_option?.DataType)
        {
            case DlsOptionDataType.Bool when _option.BoolStates is { } states
                ? states.On.Count == _length && states.Off.Count == _length : _length == 1:
                return DlsValueKind.Toggle;
            case DlsOptionDataType.UInt or DlsOptionDataType.Selection or DlsOptionDataType.Function
                when _option.NumberType is { } type && DlsValueCodec.ByteSize(type) == _length:
                return choices is { Count: > 0 } ? DlsValueKind.Choice : DlsValueKind.Number;
            case DlsOptionDataType.Ascii when _option.Encoding is { } encoding
                && !(encoding.Kind == DlsEncodingKind.Mixed && encoding.Mixed is null):
                return encoding is { Kind: DlsEncodingKind.LookupNumber, Lookup.Count: > 0 } ? DlsValueKind.Choice : DlsValueKind.Text;
            case DlsOptionDataType.DateTime when _option.DateTimeFormat is { } format
                && DlsDateTimeCodec.ByteSize(format) == _length:
                return DlsDateTimeCodec.HasDate(format)
                    ? DlsDateTimeCodec.HasTime(format) ? DlsValueKind.DateTime : DlsValueKind.Date
                    : DlsValueKind.Time;
            default:
                return DlsValueKind.Bytes;
        }
    }

    /// <summary>The value in <paramref name="sectionBytes"/>, or null when they hold none this option can have.</summary>
    public string? Decode(byte[] sectionBytes)
    {
        if (Kind == DlsValueKind.Bytes) return Convert.ToHexString(_map.ToValue(sectionBytes) ?? sectionBytes);
        if (_map.ToValue(sectionBytes) is not { } value) return null;
        switch (Kind)
        {
            case DlsValueKind.Toggle:
                bool on = _option!.BoolStates is { } states
                    ? value.SequenceEqual(states.On) || (!value.SequenceEqual(states.Off) && states.Otherwise)
                    : value[0] != 0;
                return on ? "true" : "false";
            case DlsValueKind.Date or DlsValueKind.Time or DlsValueKind.DateTime:
                return DlsDateTimeCodec.Decode(value, _option!.DateTimeFormat!);
            default:
                if (_option!.Encoding is { } encoding)
                    return DlsStringCodec.TryDecode(value, encoding, out var text) ? text : null;
                return DlsValueCodec.TryDecode(value, _option.NumberType!.Value, out var number)
                    ? number.ToString(CultureInfo.InvariantCulture) : null;
        }
    }

    /// <summary>
    /// The form <see cref="Decode"/> gives the same value, so that the two compare equal; text that is
    /// not a value is returned as it is.
    /// </summary>
    public string Normalize(string text) =>
        Kind is DlsValueKind.Date or DlsValueKind.Time or DlsValueKind.DateTime
            ? DlsDateTimeCodec.Normalize(text, _option!.DateTimeFormat!) : text;

    /// <summary>
    /// The section bytes to write for <paramref name="text"/>, or null with a message for the user in
    /// <paramref name="problem"/> when it is not a value this option can have.
    /// </summary>
    public byte[]? Encode(string text, out string? problem)
    {
        problem = null;
        byte[]? value = null;
        switch (Kind)
        {
            case DlsValueKind.Toggle:
                bool on = text == "true";
                value = _option!.BoolStates is { } states ? (on ? states.On : states.Off).ToArray() : new[] { on ? (byte)1 : (byte)0 };
                break;
            case DlsValueKind.Bytes:
                try { value = Convert.FromHexString(string.Concat(text.Where(c => !char.IsWhiteSpace(c)))); }
                catch (FormatException) { }
                problem = $"Enter {_length} byte(s) as hex.";
                break;
            case DlsValueKind.Date or DlsValueKind.Time or DlsValueKind.DateTime:
                value = DlsDateTimeCodec.Encode(text, _option!.DateTimeFormat!);
                problem = text.Length == 0 ? "This value cannot be cleared." : $"Enter a valid {(Kind == DlsValueKind.Time ? "time" : "date")}.";
                break;
            case DlsValueKind.Text or DlsValueKind.Choice when _option!.Encoding is { } encoding:
                value = CanWrite ? DlsStringCodec.Encode(text, encoding, _length) : null;
                problem = TextProblem(text, encoding);
                break;
            default:
                if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    value = DlsValueCodec.EncodeExact(number, _option!.NumberType!.Value);
                problem = "Enter a whole number in this option's range.";
                break;
        }

        var bytes = value is null ? null : _map.ToSectionBytes(value);
        if (bytes is not null) problem = null;
        else problem ??= "That value does not fit this option.";
        return bytes;
    }

    private string TextProblem(string text, DlsStringEncoding encoding)
    {
        if (!CanWrite) return "This value is read-only.";
        if (encoding.Kind == DlsEncodingKind.IPv4) return "Enter an address such as 192.168.1.50.";
        if (encoding.Kind is DlsEncodingKind.Number or DlsEncodingKind.LookupNumber) return "Enter a number in this option's range.";
        int max = MaxChars!.Value;
        bool digits = encoding.Kind == DlsEncodingKind.Bcd;
        string unit = digits ? "digits" : "characters";
        if (text.Length > max) return $"Enter at most {max} {unit}.";
        bool mustFill = encoding.FixedLength || (digits && encoding.Pad is { } pad && !char.IsAsciiHexDigit(pad));
        if (mustFill && text.Length != max) return $"Enter exactly {max} {unit}.";
        return digits ? "Use only the digits 0-9 and A-F." : "That has a character the panel cannot store.";
    }
}

/// <summary>
/// Packs and unpacks a date/time option's bit fields, per the DLS client's ExtendedDeviceDateTimeOption.
/// Bits are numbered from the most significant bit of the first byte.
/// </summary>
public static class DlsDateTimeCodec
{
    private readonly record struct Field(int Start, int Length)
    {
        public int End => Start + Length;
    }

    // Each word packs, from the low bit: start (6 bits) then length-1 (3), with flags in between.
    private static Field At(int word, int shift) => new((word >> shift) & 63, ((word >> (shift + 6)) & 7) + 1);
    private static bool Flag(int word, int bit) => ((word >> bit) & 1) != 0;

    private static bool IsUnixTime(DlsDateTimeFormat f) => Flag(f.TimeLayout, 29);
    private static bool HasSeconds(DlsDateTimeFormat f) => Flag(f.TimeLayout, 28);
    public static bool HasDate(DlsDateTimeFormat f) => f.DateLayout != 0;
    public static bool HasTime(DlsDateTimeFormat f) => f.TimeLayout != 0;

    /// <summary>Bytes the value takes, or 0 for a layout this does not support (Unix time; none is in use).</summary>
    public static int ByteSize(DlsDateTimeFormat f)
    {
        if (IsUnixTime(f) || (!HasDate(f) && !HasTime(f))) return 0;
        return (Fields(f).Max(x => x.End) + 7) / 8;
    }

    private static IEnumerable<Field> Fields(DlsDateTimeFormat f)
    {
        if (HasDate(f)) { yield return At(f.DateLayout, 0); yield return At(f.DateLayout, 10); yield return At(f.DateLayout, 20); }
        if (HasTime(f)) { yield return At(f.TimeLayout, 0); yield return At(f.TimeLayout, 9); }
        if (HasTime(f) && HasSeconds(f)) yield return At(f.TimeLayout, 18);
    }

    private static string Format(DlsDateTimeFormat f)
    {
        string time = HasSeconds(f) ? "HH:mm:ss" : "HH:mm";
        return !HasTime(f) ? "yyyy-MM-dd" : HasDate(f) ? "yyyy-MM-dd'T'" + time : time;
    }

    /// <summary>Empty when the bytes mean "not set"; null when they are not a date/time.</summary>
    public static string? Decode(byte[] bytes, DlsDateTimeFormat f)
    {
        if (f.NotSet is { } notSet && bytes.SequenceEqual(notSet)) return "";
        if (bytes.Length != ByteSize(f)) return null;

        int year = 2000, month = 1, day = 1, hour = 0, minute = 0, second = 0;
        if (HasDate(f))
        {
            bool bcd = Flag(f.DateLayout, 30);
            int twoDigits = Read(bytes, At(f.DateLayout, 0), bcd || Flag(f.DateLayout, 31)) + (Flag(f.DateLayout, 9) ? 1 : 0);
            if (twoDigits > 99) return null;
            year = twoDigits + (twoDigits >= 90 ? 1900 : 2000);
            month = Read(bytes, At(f.DateLayout, 10), bcd) + (Flag(f.DateLayout, 19) ? 1 : 0);
            day = Read(bytes, At(f.DateLayout, 20), bcd) + (Flag(f.DateLayout, 29) ? 1 : 0);
        }
        if (HasTime(f))
        {
            bool bcd = Flag(f.TimeLayout, 27);
            hour = Read(bytes, At(f.TimeLayout, 0), bcd);
            minute = Read(bytes, At(f.TimeLayout, 9), bcd);
            if (HasSeconds(f)) second = Read(bytes, At(f.TimeLayout, 18), bcd);
        }
        if (month is < 1 or > 12 || day < 1 || day > System.DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 || second > 59)
            return null;
        return new System.DateTime(year, month, day, hour, minute, second).ToString(Format(f), CultureInfo.InvariantCulture);
    }

    /// <summary>A date/time rewritten in the form <see cref="Decode"/> returns; other text as it is.</summary>
    public static string Normalize(string text, DlsDateTimeFormat f) =>
        TryParse(text, f, out var value) ? value.ToString(Format(f), CultureInfo.InvariantCulture) : text;

    // Zero seconds may be missing or extra: a browser's time field leaves them out, and Blazor adds them.
    private static bool TryParse(string text, DlsDateTimeFormat f, out System.DateTime value)
    {
        string format = Format(f);
        var formats = !HasTime(f) ? new[] { format }
            : HasSeconds(f) ? new[] { format, format[..^3] } : new[] { format, format + ":ss" };
        return System.DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.NoCurrentDateDefault, out value)
            && (HasSeconds(f) || value.Second == 0);
    }

    /// <summary>The bytes for a value in the form <see cref="Decode"/> returns, or null when it is not one.</summary>
    public static byte[]? Encode(string text, DlsDateTimeFormat f)
    {
        if (string.IsNullOrWhiteSpace(text)) return f.NotSet?.ToArray();
        string format = Format(f);
        if (!TryParse(text, f, out var value)) return null;
        if (HasDate(f) && value.Year is < 1990 or > 2089) return null; // two-digit year

        var bytes = new byte[ByteSize(f)];
        if (HasDate(f))
        {
            bool bcd = Flag(f.DateLayout, 30);
            Write(bytes, At(f.DateLayout, 0), value.Year % 100 - (Flag(f.DateLayout, 9) ? 1 : 0), bcd || Flag(f.DateLayout, 31));
            Write(bytes, At(f.DateLayout, 10), value.Month - (Flag(f.DateLayout, 19) ? 1 : 0), bcd);
            Write(bytes, At(f.DateLayout, 20), value.Day - (Flag(f.DateLayout, 29) ? 1 : 0), bcd);
        }
        if (HasTime(f))
        {
            bool bcd = Flag(f.TimeLayout, 27);
            Write(bytes, At(f.TimeLayout, 0), value.Hour, bcd);
            Write(bytes, At(f.TimeLayout, 9), value.Minute, bcd);
            if (HasSeconds(f)) Write(bytes, At(f.TimeLayout, 18), value.Second, bcd);
        }
        // Reading it back catches a field too narrow for its number.
        return Decode(bytes, f) == value.ToString(format, CultureInfo.InvariantCulture) ? bytes : null;
    }

    private static int Read(byte[] bytes, Field field, bool bcd)
    {
        int value = 0;
        for (int bit = field.Start; bit < field.End; bit++)
            value = (value << 1) | ((bytes[bit / 8] >> (7 - bit % 8)) & 1);
        return bcd ? (value >> 4) * 10 + (value & 0xF) : value;
    }

    private static void Write(byte[] bytes, Field field, int value, bool bcd)
    {
        if (bcd) value = ((value / 10) << 4) | (value % 10);
        for (int bit = field.End - 1; bit >= field.Start; bit--, value >>= 1)
            if ((value & 1) != 0) bytes[bit / 8] |= (byte)(0x80 >> (bit % 8));
    }
}
