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

using System;
using System.Linq;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>Section numbers written the way DLS writes them.</summary>
public class DlsSectionTextTests
{
    private static MappedSection Section(ushort[] numbers, byte[]? digits = null, byte[]? mask = null, byte index = 0) => new()
    {
        SectionNumbers = numbers,
        SubSectionLengths = digits ?? Array.Empty<byte>(),
        Length = (byte)(mask?.Length ?? 1),
        Mask = mask,
        Index = index,
    };

    private static string Describe(params MappedSection[] sections) => DlsSectionText.Describe(
        new OptionSectionMap { Option = new OptionId { CategoryId = 1, TypeId = 1 }, Sections = sections });

    [Fact]
    public void Each_number_has_its_own_brackets_and_width()
    {
        Assert.Equal("[000][001][001]", Describe(Section(new ushort[] { 0, 1, 1 }, new byte[] { 3, 3, 3 })));
        Assert.Equal("[9000][014][001]", Describe(Section(new ushort[] { 9000, 14, 1 }, new byte[] { 4, 3, 3 })));
        Assert.Equal("[013]", Describe(Section(new ushort[] { 13 })));
    }

    [Theory]
    [InlineData(new byte[] { 0x08 }, "[013] - 4")]
    [InlineData(new byte[] { 0x80, 0x00 }, "[013] - 8")]
    [InlineData(new byte[] { 0x00, 0x01 }, "[013][9] - 1")]
    [InlineData(new byte[] { 0x03 }, "[013]")]
    [InlineData(new byte[] { 0xFF, 0x00 }, "[013]")]
    public void A_single_bit_shows_its_toggle(byte[] mask, string expected) =>
        Assert.Equal(expected, Describe(Section(new ushort[] { 13 }, new byte[] { 3 }, mask)));

    [Fact]
    public void Index_module_virtual_prefix_and_several_sections_are_shown()
    {
        Assert.Equal("[005][002] > 2", Describe(Section(new ushort[] { 5, 2 }, index: 2)));
        Assert.Equal("[*][005]#3", Describe(Section(new ushort[] { 5 }) with { Virtual = true, ModuleNumber = 3 }));
        Assert.Equal("[001], [002]", Describe(Section(new ushort[] { 1 }), Section(new ushort[] { 2 })));
        Assert.Equal("[851][005]", DlsSectionText.Describe(
            new OptionSectionMap { Option = new OptionId { CategoryId = 1, TypeId = 1 }, Sections = new[] { Section(new ushort[] { 5 }) } }, "851"));
    }

    // Opt-in: set NEOHUB_DLS_ARCHIVES to a DLS install's Archives directory.
    [Fact]
    public void Catalog_prefixes_are_short_words_or_numbers_when_install_is_present()
    {
        var dir = Environment.GetEnvironmentVariable("NEOHUB_DLS_ARCHIVES");
        if (string.IsNullOrEmpty(dir) || !System.IO.Directory.Exists(dir)) return;

        var prefixes = System.IO.Directory.GetFiles(dir, "*.sec.bin")
            .ToDictionary(f => System.IO.Path.GetFileName(f)!, f => DlsOptionMapReader.Parse(System.IO.File.ReadAllBytes(f)).SectionNumberPrefix);
        Assert.All(prefixes, p => Assert.True(p.Value.Length < 10 && p.Value.All(char.IsAsciiLetterOrDigit), $"{p.Key}: '{p.Value}'"));
        Assert.Contains(prefixes, p => p.Value == "851");
    }
}
