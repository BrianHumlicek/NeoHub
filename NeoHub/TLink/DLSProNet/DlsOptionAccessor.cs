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
/// Reads and writes a device's option values by <see cref="OptionId"/>, joining the parsed
/// section-number option map (<see cref="DlsOptionMap"/>) to the section-number read/write
/// instruction layer (<see cref="SectionNumberReadWrite"/>) over a session. This is the
/// end-to-end top edge of the DLSProNet section-number path: an option is looked up in the
/// map, its sections are read/written with the map's command codes, and the per-section bytes
/// are joined into (or split from) the option's full value. Masks come from the map; every
/// section is a single section-number ID.
/// </summary>
internal sealed class DlsOptionAccessor
{
    private readonly DlsOptionMap _map;
    private readonly SectionNumberReadWrite _readWrite;
    private readonly Dictionary<OptionId, OptionSectionMap> _byOption;

    public DlsOptionAccessor(DlsOptionMap map, IDLSProNetSession session)
    {
        _map = map ?? throw new ArgumentNullException(nameof(map));
        _readWrite = new SectionNumberReadWrite(session);

        _byOption = new Dictionary<OptionId, OptionSectionMap>(map.Options.Count);
        foreach (var option in map.Options)
            _byOption[option.Option] = option;
    }

    /// <summary>Find an option's section mapping, if the device map defines it.</summary>
    public bool TryGetOption(OptionId option, out OptionSectionMap sectionMap) =>
        _byOption.TryGetValue(option, out sectionMap!);

    /// <summary>Total byte length of an option (the sum of its sections' lengths).</summary>
    public static int OptionByteLength(OptionSectionMap sectionMap)
    {
        int total = 0;
        foreach (var section in sectionMap.Sections)
            total += section.Length;
        return total;
    }

    /// <summary>
    /// Read an option's full value: each section is read with the map's upload/data-response
    /// commands and the per-section bytes are concatenated in section order.
    /// </summary>
    public async Task<Result<byte[]>> ReadOptionAsync(OptionId option, CancellationToken ct = default)
    {
        if (!_byOption.TryGetValue(option, out var sectionMap))
            return Result<byte[]>.Fail(TLinkErrorCode.ConfigurationError, "Option is not defined in this device map.");

        var items = new SectionNumberReadItem[sectionMap.Sections.Count];
        for (int i = 0; i < items.Length; i++)
            items[i] = new SectionNumberReadItem
            {
                Range = sectionMap.Sections[i].ToWireRange(),
                Length = sectionMap.Sections[i].Length,
            };

        var read = await _readWrite.ReadAsync(_map.UploadCommand, _map.DataResponseCommand, items, ct);
        if (read.IsFailure)
            return Result<byte[]>.Fail(read.Error!.Value);

        int total = 0;
        foreach (var part in read.Value)
            total += part.Length;

        var result = new byte[total];
        int offset = 0;
        foreach (var part in read.Value)
        {
            Array.Copy(part, 0, result, offset, part.Length);
            offset += part.Length;
        }

        return Result<byte[]>.Ok(result);
    }

    /// <summary>
    /// Write an option's full value: the value is split across the option's sections by their
    /// lengths and written with the map's download command, applying each section's mask. The
    /// value length must equal the option's total section length.
    /// </summary>
    public async Task<Result> WriteOptionAsync(OptionId option, ReadOnlyMemory<byte> value, CancellationToken ct = default)
    {
        if (!_byOption.TryGetValue(option, out var sectionMap))
            return Result.Fail(TLinkErrorCode.ConfigurationError, "Option is not defined in this device map.");

        int expected = OptionByteLength(sectionMap);
        if (value.Length != expected)
            throw new ArgumentException(
                $"Option is {expected} bytes but {value.Length} were supplied.", nameof(value));

        var items = new SectionNumberWriteItem[sectionMap.Sections.Count];
        int offset = 0;
        for (int i = 0; i < items.Length; i++)
        {
            var section = sectionMap.Sections[i];
            var slice = value.Slice(offset, section.Length);
            offset += section.Length;

            var mask = section.EffectiveMask;
            items[i] = new SectionNumberWriteItem
            {
                Range = section.ToWireRange(),
                Value = slice,
                Mask = mask is null ? (ReadOnlyMemory<byte>?)null : mask.ToArray(),
            };
        }

        return await _readWrite.WriteAsync(_map.DownloadCommand, items, ct);
    }
}
