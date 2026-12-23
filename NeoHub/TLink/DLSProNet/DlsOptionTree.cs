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
/// The kind of a view-layer option node, decoded from its ViewOption subtype in the <c>.vin</c>
/// ViewDevice archive. <see cref="Group"/> is a container (section/category heading) that holds
/// children; the rest are leaves whose data type matches the corresponding
/// <see cref="DlsOptionDataType"/> on the option graph.
/// </summary>
public enum DlsViewOptionKind : byte
{
    /// <summary>A grouping node (a heading in DLS's option tree); holds child nodes, carries no value.</summary>
    Group,
    /// <summary>A boolean (enabled/disabled) leaf.</summary>
    Bool,
    /// <summary>An unsigned numeric leaf.</summary>
    Number,
    /// <summary>An enumerated selection leaf.</summary>
    Selection,
    /// <summary>A function leaf (a selection used to invoke a panel function).</summary>
    Function,
    /// <summary>A string leaf (labels, phone numbers, …).</summary>
    String,
    /// <summary>A date/time leaf.</summary>
    DateTime,
    /// <summary>An opaque binary leaf.</summary>
    Binary,
}

/// <summary>
/// One node of DLS's option tree, read from the <c>.vin</c> ViewDevice archive. A node is addressed
/// by the same <see cref="OptionId"/> layout as the section-number map (<see cref="DlsOptionMap"/>)
/// and the option graph (<see cref="DlsDeviceOptions"/>), so a leaf joins by <see cref="OptionId"/>
/// to its mapped section (placement) and typed option (data type). <see cref="ShortPhraseId"/> /
/// <see cref="LongPhraseId"/> are the DLS base-phrase ids of the node's display name — resolved to
/// text through the label seam (<c>IDlsLabelSource</c>) from the user's own install; NeoHub ships
/// none of that text and falls back to the structural name when the seam is empty.
/// </summary>
public sealed class DlsViewOptionNode
{
    public required OptionId Option { get; init; }
    public required DlsViewOptionKind Kind { get; init; }

    /// <summary>DLS base-phrase id of the short (field) display name, or 0 for "no phrase".</summary>
    public uint ShortPhraseId { get; init; }

    /// <summary>DLS base-phrase id of the long (descriptive) display name, or 0 for "no phrase".</summary>
    public uint LongPhraseId { get; init; }

    /// <summary>
    /// Offsets added to the option's category, type, second-type and partition index (in that order)
    /// when they fill the <c>{0}</c>..<c>{3}</c> of its display name; null for none.
    /// </summary>
    public IReadOnlyList<short>? LabelOffsets { get; init; }

    /// <summary>
    /// For a selection, the arguments that fill each choice's display text, by selection value (only
    /// choices that have any); null when no choice does.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>>? ChoiceArguments { get; init; }

    /// <summary>True when the view marks this option read-only (shown, not editable).</summary>
    public bool ReadOnly { get; init; }

    /// <summary>True when the view marks this option hidden (not shown in DLS's own UI).</summary>
    public bool Hidden { get; init; }

    /// <summary>
    /// For a <see cref="DlsViewOptionKind.Group"/>, its child nodes in file order (leaf options,
    /// sub-groups, then dependant options); empty for a leaf. Within-group display ordering from a
    /// device's <c>.displayOrder.bin</c> is applied by the consumer, not stored here.
    /// </summary>
    public List<DlsViewOptionNode> Children { get; } = new();

    public bool IsGroup => Kind == DlsViewOptionKind.Group;
}

/// <summary>
/// DLS's option tree for one device, read from a <c>.vin</c> ViewDevice archive: the functional
/// grouping DLS presents (System / Zones / Communications / … and their sub-groups down to the
/// individual options), as opposed to the flat option graph (<see cref="DlsDeviceOptions"/>) or the
/// section-number map (<see cref="DlsOptionMap"/>). <see cref="Roots"/> are the top-level groups;
/// <see cref="ByOption"/> indexes every node by its <see cref="OptionId"/> for joining to a mapped
/// option row. The code that reads this out of a DLS install's <c>.vin</c> archive lives in the DLS
/// reader assembly (<c>DlsViewDeviceReader</c>), not here.
/// </summary>
public sealed class DlsOptionTree
{
    public required ushort DeviceTypeId { get; init; }
    public required byte DeviceVersionId { get; init; }
    public required string DeviceType { get; init; }
    public required string DeviceVersion { get; init; }
    public required string DeviceVariant { get; init; }

    /// <summary>The device's top-level view options (from <c>viewDeviceViewOptionIndexes</c>).</summary>
    public required IReadOnlyList<DlsViewOptionNode> Roots { get; init; }

    /// <summary>
    /// Every node reachable from a root, by its <see cref="OptionId"/> (last wins on a duplicate id).
    /// View options not reachable from any root are not in DLS's navigable tree and are not included;
    /// a consumer surfaces any that are still addressable (e.g. an "Ungrouped" branch).
    /// </summary>
    public required IReadOnlyDictionary<OptionId, DlsViewOptionNode> ByOption { get; init; }
}
