// DSC TLink - a communications library for DSC Powerseries NEO alarm panels
// Copyright (C) 2024 Brian Humlicek
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.

using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet.Standalone;
using Xunit;

namespace DSC.TLink.Tests;

/// <summary>
/// Round-trips an option tree through the snapshot DTOs (<see cref="SnapshotMapping.ToDto(DlsOptionTree)"/>
/// / <see cref="SnapshotMapping.FromDto(SnapshotTree)"/>). The on-disk form holds the tree as a flat node
/// list with children and roots as indexes, so this guards that index-based serialization against an
/// off-by-one that would silently rewire the grouping.
/// </summary>
public class SnapshotTreeMappingTests
{
    private static OptionId Id(ushort category, ushort type) => new() { CategoryId = category, TypeId = type };

    [Fact]
    public void Tree_round_trips_through_the_snapshot_dtos()
    {
        var arguments = new Dictionary<int, IReadOnlyList<string>> { [5] = new[] { "005", "1" } };
        var leafA = new DlsViewOptionNode { Option = Id(1, 1), Kind = DlsViewOptionKind.Bool, ShortPhraseId = 100 };
        var leafB = new DlsViewOptionNode { Option = Id(1, 3), Kind = DlsViewOptionKind.Number, ShortPhraseId = 201, ReadOnly = true, LabelOffsets = new short[] { 0, 1 }, ChoiceArguments = arguments };
        var sub = new DlsViewOptionNode { Option = Id(1, 2), Kind = DlsViewOptionKind.Group };
        sub.Children.Add(leafB);
        var root = new DlsViewOptionNode { Option = Id(2, 40), Kind = DlsViewOptionKind.Group, LongPhraseId = 303 };
        root.Children.Add(leafA);
        root.Children.Add(sub);

        var tree = new DlsOptionTree
        {
            DeviceTypeId = 0x59,
            DeviceVersionId = 0x10,
            DeviceType = "SCW9057",
            DeviceVersion = "v1.0",
            DeviceVariant = "",
            Roots = new[] { root },
            ByOption = new Dictionary<OptionId, DlsViewOptionNode>
            {
                [root.Option] = root,
                [leafA.Option] = leafA,
                [sub.Option] = sub,
                [leafB.Option] = leafB,
            },
        };

        var back = SnapshotMapping.FromDto(SnapshotMapping.ToDto(tree));

        // Device identity carries across.
        Assert.Equal((ushort)0x59, back.DeviceTypeId);
        Assert.Equal((byte)0x10, back.DeviceVersionId);
        Assert.Equal("SCW9057", back.DeviceType);
        Assert.Equal("v1.0", back.DeviceVersion);

        // Shape: one root, four nodes, children in file order, flags and phrase ids preserved.
        Assert.Equal(4, back.ByOption.Count);
        var r = Assert.Single(back.Roots);
        Assert.Equal(root.Option, r.Option);
        Assert.Equal(303u, r.LongPhraseId);
        Assert.Equal(2, r.Children.Count);

        var a = r.Children[0];
        Assert.False(a.IsGroup);
        Assert.Equal(DlsViewOptionKind.Bool, a.Kind);
        Assert.Equal(100u, a.ShortPhraseId);
        Assert.False(a.ReadOnly);

        var s = r.Children[1];
        Assert.True(s.IsGroup);
        var b = Assert.Single(s.Children);
        Assert.Equal(Id(1, 3), b.Option);
        Assert.Equal(DlsViewOptionKind.Number, b.Kind);
        Assert.Equal(201u, b.ShortPhraseId);
        Assert.True(b.ReadOnly);
        Assert.Equal(new short[] { 0, 1 }, b.LabelOffsets);
        Assert.Equal(new[] { "005", "1" }, b.ChoiceArguments![5]);
        Assert.Null(a.ChoiceArguments);

        // ByOption is keyed by OptionId and resolves back to the same node instances.
        Assert.Same(b, back.ByOption[Id(1, 3)]);
    }
}
