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
/// The data type an option carries, decoded from its DeviceOption subtype in the <c>.com.vin</c>
/// option graph. Tells the read/write layer how to interpret the raw section bytes a
/// <see cref="DlsOptionMap"/> entry addresses.
/// </summary>
public enum DlsOptionDataType
{
    /// <summary>A boolean (enabled/disabled) option.</summary>
    Bool,
    /// <summary>An unsigned numeric option (value width/endianness given by its NumberType).</summary>
    UInt,
    /// <summary>An enumerated selection (value maps to a named choice).</summary>
    Selection,
    /// <summary>An ASCII/encoded string option (labels, phone numbers, …).</summary>
    Ascii,
    /// <summary>An opaque binary option (raw bytes).</summary>
    Raw,
    /// <summary>A date/time option.</summary>
    DateTime,
    /// <summary>A function option (a selection used to invoke a panel function).</summary>
    Function,
}

/// <summary>One option from the device option graph: its <see cref="OptionId"/> and decoded type.</summary>
public sealed record DlsOption
{
    public required OptionId Option { get; init; }
    public required DlsOptionDataType DataType { get; init; }

    /// <summary>
    /// For a numeric or selection option, the byte codec (width/endianness/encoding) for its value;
    /// null for other types, or for a selection option in an archive too old to carry one.
    /// </summary>
    public DlsNumberType? NumberType { get; init; }

    /// <summary>
    /// For an <see cref="DlsOptionDataType.Ascii"/> (string) option, how its value field is encoded
    /// (code page / BCD / IPv4 / number-as-text / DSC tables), captured from the option graph's
    /// per-string encoding block; null for other types. Lets <see cref="DlsStringCodec"/> decode the
    /// raw section bytes to readable text instead of showing a padded hex run.
    /// </summary>
    public DlsStringEncoding? Encoding { get; init; }

    /// <summary>
    /// For a <see cref="DlsOptionDataType.Bool"/> that spells out its two states as byte strings, what
    /// they are; null for a plain one (1 = on). "On" is not always the non-zero one.
    /// </summary>
    public DlsBoolStates? BoolStates { get; init; }

    /// <summary>For a <see cref="DlsOptionDataType.DateTime"/>, where its fields sit; null when unsupported.</summary>
    public DlsDateTimeFormat? DateTimeFormat { get; init; }
}

/// <summary>The byte strings a bool option stores for each state.</summary>
/// <param name="On">Stored when on.</param>
/// <param name="Off">Stored when off.</param>
/// <param name="Otherwise">The state any other stored bytes stand for.</param>
public sealed record DlsBoolStates(IReadOnlyList<byte> On, IReadOnlyList<byte> Off, bool Otherwise);

/// <summary>
/// The bit layout of a date/time option, kept as the two packed words the <c>.com.vin</c> stores
/// (decoded by <see cref="DlsDateTimeCodec"/>), and the bytes that mean "not set", if it has any.
/// </summary>
public sealed record DlsDateTimeFormat(int DateLayout, int TimeLayout, IReadOnlyList<byte>? NotSet);

/// <summary>
/// The typed option graph read from a DLS device archive (a <c>.com.vin</c>): every option the
/// device defines, with the data type decoded from its DeviceOption subtype. Each option's
/// <see cref="OptionId"/> is stored with the same layout as the section-number map
/// (<see cref="DlsOptionMap"/>), so the two join by <see cref="OptionId"/> to give each mapped
/// section both its on-wire placement and its data type. The code that reads this out of a DLS
/// install's <c>.com.vin</c> archive lives in the DLS reader assembly
/// (<c>DlsDeviceOptionsReader</c>), not here.
/// </summary>
public sealed class DlsDeviceOptions
{
    public required IReadOnlyList<DlsOption> Options { get; init; }
}
