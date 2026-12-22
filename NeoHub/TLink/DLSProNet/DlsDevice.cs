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
/// A DLS device definition (the header of a device archive): how the device identifies itself
/// and the settings that name its option-map files. The device archive's file name encodes the
/// type/version (e.g. <c>0059_13…</c> = type 0x0059, version 0x13); the settings dictionary
/// names the section-number map, the linear-address map, and the sections file this device uses.
/// The code that reads this out of a DLS install's <c>.com.vin</c> archive lives in the DLS
/// reader assembly (<c>DlsDeviceReader</c>), not here.
/// </summary>
public sealed class DlsDevice
{
    private const string SectionNumberMapSetting = "OptionIDSectionNumberMapName";
    private const string AddressMapSetting = "OptionIDAddressMapName";
    private const string SectionsFileSetting = "SectionsFile";

    public required string DeviceVariant { get; init; }
    public required string DeviceType { get; init; }
    public required string DeviceVersion { get; init; }
    public required ushort DeviceTypeId { get; init; }
    public required byte DeviceVersionId { get; init; }

    /// <summary>The device's wire protocol, e.g. a section-number or legacy address protocol.</summary>
    public required string DeviceProtocol { get; init; }

    /// <summary>The device settings dictionary (string → string), as stored in the archive.</summary>
    public required IReadOnlyDictionary<string, string?> Settings { get; init; }

    /// <summary>The section-number option-map file this device uses (a <c>.sec.bin</c>), if set.</summary>
    public string? SectionNumberMapName => Setting(SectionNumberMapSetting);

    /// <summary>The linear-address option-map file this device uses (a <c>.map.bin</c>), if set.</summary>
    public string? AddressMapName => Setting(AddressMapSetting);

    /// <summary>The sections file this device uses, if set.</summary>
    public string? SectionsFileName => Setting(SectionsFileSetting);

    private string? Setting(string key) => Settings.TryGetValue(key, out var value) ? value : null;
}
