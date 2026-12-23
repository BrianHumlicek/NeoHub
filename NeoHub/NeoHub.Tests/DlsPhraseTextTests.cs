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

using System.Collections.Generic;
using System.Linq;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>Filling the numbered placeholders of DLS display text. The templates here are made up.</summary>
public class DlsPhraseTextTests
{
    private static DlsViewOptionNode Node(short[]? offsets = null) => new()
    {
        Option = new OptionId { CategoryId = 2, CategoryIndex = 7, TypeId = 4, PartitionIndex = 3 },
        Kind = DlsViewOptionKind.String,
        LabelOffsets = offsets,
    };

    [Theory]
    [InlineData("Thing {0}", null, "Thing 7")]
    [InlineData("Line {1}", new short[] { 0, 1 }, "Line 1")]          // no index counts as 0, plus its offset
    [InlineData("Area {3} - {4}", null, "Area 3")]                    // {4} is another option's text: dropped
    [InlineData("Thing {0}", new short[] { -1 }, "Thing 6")]
    [InlineData("Plain - text -", null, "Plain - text -")]            // nothing to fill, nothing touched
    public void Option_names_take_the_options_own_indexes(string template, short[]? offsets, string expected) =>
        Assert.Equal(expected, DlsPhraseText.ForOption(template, Node(offsets)));

    [Fact]
    public void Choices_take_their_own_arguments()
    {
        var choices = new[] { new DlsSelectionChoice(1, "{0} Wait {1}"), new DlsSelectionChoice(2, "{0} Wait {1}"), new DlsSelectionChoice(3, "Now") };
        var arguments = new Dictionary<int, IReadOnlyList<string>> { [1] = new[] { "001", "1" }, [2] = new[] { "002", "2" } };

        var named = DlsPhraseText.ForChoices(choices, arguments);

        Assert.Equal(new[] { "001 Wait 1", "002 Wait 2", "Now" }, named.Select(c => c.Label));
        Assert.Equal(new[] { "1", "2", "3" }, named.Select(c => c.Value));
    }

    [Fact]
    public void Choices_that_would_read_the_same_show_their_value() =>
        Assert.Equal(new[] { "Wait (1)", "Wait (2)", "Now" }, DlsPhraseText.ForChoices(
            new[] { new DlsSelectionChoice(1, "{0} Wait {1}"), new DlsSelectionChoice(2, "{0} Wait {1}"), new DlsSelectionChoice(3, "{0} Now") },
            null).Select(c => c.Label));
}
