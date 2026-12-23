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

using System.Collections;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

// The ViewOption subtype tag (Tyco.TSP.ViewOptions.ViewOptionType, a byte enum). The order is fixed
// by the wire format; it selects each record's value-field layout. Only the subtypes the DLS 1.71
// catalog actually serializes are read; the two it never emits throw rather than risk an untested path.
internal enum ViewOptionType : byte
{
    ExtendedViewDateTimeOption = 0,
    ViewBinaryFunctionOption,
    ViewBinaryOption,
    ViewBoolOptionEnabled,
    ViewBoolOptionDisabled,
    ViewDateTimeOption,
    ViewFunctionOption,
    ViewNumberOption,
    ViewStringOption,
    ViewSelectionOption,
    ViewOptionGroup,
}

// The ValidaterType tag (a byte enum). Only the five the catalog emits are read; the rest throw.
internal enum ValidaterType : byte
{
    DateTimeValidate = 0,
    EncodingStringValidate,
    NumberValidate,
    SelectionValidate,
    StringValidate,
    UniqueNumberValidate,
    UniqueSelectionValidate,
    LuhnStringValidate,
    ExtendedNumberValidate,
    DynamicZoneNumberValidate,
    DynamicUserNumberValidate,
    DynamicPartitionNumberValidate,
    DynamicPgmNumberValidate,
    ExcludedListStringValidate,
}

/// <summary>
/// Reads a DLS ViewDevice archive (a <c>.vin</c>, the view/presentation layer that pairs with a
/// device's <c>.com.vin</c> option graph) into a <see cref="DlsOptionTree"/>: the functional option
/// tree DLS presents. Re-expresses ViewDevice's deserialization — the header, the view index tables,
/// the description and validater pools, and the ViewOption list — keeping each option's
/// <see cref="OptionId"/>, kind and display-name phrase ids and advancing past the value fields. The
/// group→children hierarchy comes from the <c>allViewOptionGroupViewOptionIndexes</c> table; each
/// option's display-name phrase ids come from <c>allViewOptionDescriptionIndexes</c> → the
/// description pool. Validated to parse every <c>.vin</c> in the DLS 1.71 catalog cleanly. Parsing a
/// DLS install file, so it lives in the DLS reader assembly; it produces the wire-vocabulary
/// <see cref="DlsOptionTree"/> defined in DSC.TLink.
/// </summary>
internal static class DlsViewDeviceReader
{
    // Sentinel the writer uses for "no explicit value / default-filled" in NumberOption/BinaryOption.
    private const int DefaultValueSentinel = 0x0FFFFFFF;

    public static DlsOptionTree Parse(byte[] data)
    {
        var reader = new FastSerializationReader(data);

        // ---- header -----------------------------------------------------------------------
        ushort version = reader.ReadUInt16();
        reader.SerializationVersion = version;
        reader.ReadByteArray();                  // file version (ASCII bytes)
        reader.ReadString();                     // file name
        string deviceType = reader.ReadString() ?? "";
        string deviceVersion = reader.ReadString() ?? "";
        string deviceVariant = version >= 12 ? reader.ReadString() ?? "" : "";
        ushort deviceTypeId = reader.ReadUInt16();
        byte deviceVersionId = reader.ReadByte();
        reader.ReadByte();                       // device category
        reader.ReadByte();                       // (reserved)
        reader.ReadBoolean();                    // can be alone
        reader.ReadBoolean();                    // accepts shared connection
        reader.ReadUInt32();                     // device display phrase
        reader.ReadStringDictionary();           // settings

        if (version >= 15)
            for (int i = 0; i < 4; i++)
                reader.ReadOptimizedInt32();     // DevicePropertiesContainer: Max partitions/zones/users/pgms

        // ---- index tables -----------------------------------------------------------------
        // allViewOptionDescriptionIndexes: option index -> description pool index.
        var descriptionIndexes = reader.ReadIntListAny() ?? new List<int>();

        BitArray? readOnly = null, hidden = null;
        if (version >= 13)
        {
            readOnly = reader.ReadBitArray();    // allViewOptionsReadOnly
            hidden = reader.ReadBitArray();      // allViewOptionsHidden
        }

        SkipIntListTable(reader);                // allDescriptionViewOptionIndexes
        SkipIntListTable(reader);                // allActionActionIndexes
        SkipIntListTable(reader);                // allActionOptionIndexes
        SkipIntListTable(reader);                // allValidatorOptionIndexes
        // allViewOptionValidaterIndexes: option index -> validater pool index.
        var validaterIndexes = ReadIntPairTable(reader);
        SkipIntPairTable(reader);                // allViewFunctionOptionParameterIndexes

        // allViewOptionGroupViewOptionIndexes: group option index -> [leaf indexes (+ self), sub-group
        // indexes, dependant indexes]. This is the tree.
        var groupChildIndexes = ReadGroupViewOptionIndexes(reader);

        SkipIntListTable(reader);                // allViewOptionGroupActionIndexes
        // viewDeviceViewOptionIndexes: the device's top-level view options — the tree's real roots.
        var rootIndexes = reader.ReadIntListAny() ?? new List<int>();
        reader.ReadIntListAny();                 // viewDeviceActionIndexes

        // ---- description pool (display-name phrase ids) -----------------------------------
        int descriptionCount = reader.ReadOptimizedInt32();
        var descriptions = new (uint Short, uint Long, short[]? Offsets)[descriptionCount];
        for (int i = 0; i < descriptionCount; i++)
        {
            uint shortPhrase = reader.ReadUInt32();
            uint longPhrase = reader.ReadUInt32();
            var offsets = reader.ReadInt16Array(); // args modifier
            descriptions[i] = (shortPhrase, longPhrase, offsets is { Length: > 0 } ? offsets : null);
        }

        // ---- validater pool (only the choices' text arguments are kept) --------------------
        int validaterCount = reader.ReadOptimizedInt32();
        var choiceArguments = new IReadOnlyDictionary<int, IReadOnlyList<string>>?[validaterCount];
        for (int i = 0; i < validaterCount; i++)
            choiceArguments[i] = ReadValidater(reader);

        // ---- view option list -------------------------------------------------------------
        var options = new List<(ViewOptionType Type, OptionId Id, DlsViewOptionKind Kind)>();
        if (version >= 16)
        {
            int total = reader.ReadOptimizedInt32();
            while (options.Count < total)
            {
                var subtype = (ViewOptionType)reader.ReadByte();
                int count = reader.ReadOptimizedInt32();
                for (int i = 0; i < count; i++)
                    options.Add(ReadViewOption(reader, subtype, version));
            }
        }
        else
        {
            int total = reader.ReadOptimizedInt32();
            for (int i = 0; i < total; i++)
            {
                var subtype = (ViewOptionType)reader.ReadByte();
                options.Add(ReadViewOption(reader, subtype, version));
            }
        }

        // ---- assemble the tree ------------------------------------------------------------
        return BuildTree(options, descriptionIndexes, descriptions, validaterIndexes, choiceArguments, readOnly, hidden, groupChildIndexes,
            rootIndexes, deviceTypeId, deviceVersionId, deviceType, deviceVersion, deviceVariant);
    }

    // ---- tree assembly -------------------------------------------------------------------

    private static DlsOptionTree BuildTree(
        List<(ViewOptionType Type, OptionId Id, DlsViewOptionKind Kind)> options,
        List<int> descriptionIndexes,
        (uint Short, uint Long, short[]? Offsets)[] descriptions,
        Dictionary<int, int> validaterIndexes,
        IReadOnlyDictionary<int, IReadOnlyList<string>>?[] choiceArguments,
        BitArray? readOnly,
        BitArray? hidden,
        List<(int Group, List<List<int>> Lists)> groupChildIndexes,
        List<int> rootIndexes,
        ushort deviceTypeId, byte deviceVersionId, string deviceType, string deviceVersion, string deviceVariant)
    {
        int n = options.Count;
        var nodes = new DlsViewOptionNode[n];
        for (int i = 0; i < n; i++)
        {
            (uint shortPhrase, uint longPhrase, short[]? offsets) = i < descriptionIndexes.Count
                && descriptionIndexes[i] >= 0 && descriptionIndexes[i] < descriptions.Length
                    ? descriptions[descriptionIndexes[i]]
                    : (0u, 0u, null);

            nodes[i] = new DlsViewOptionNode
            {
                Option = options[i].Id,
                Kind = options[i].Kind,
                ShortPhraseId = shortPhrase,
                LongPhraseId = longPhrase,
                LabelOffsets = offsets,
                ChoiceArguments = validaterIndexes.TryGetValue(i, out int v) && v >= 0 && v < choiceArguments.Length
                    ? choiceArguments[v] : null,
                ReadOnly = Flag(readOnly, i),
                Hidden = Flag(hidden, i),
            };
        }

        // Group -> children. list[0] = leaf options with the group's own index appended; list[1] =
        // sub-groups; list[2] = dependant options. Children keep file order: leaves, sub-groups, then
        // dependants (minus the group's own self reference).
        foreach (var (group, lists) in groupChildIndexes)
        {
            if (group < 0 || group >= n) continue;
            var node = nodes[group];
            void Add(List<int>? indexes)
            {
                if (indexes is null) return;
                foreach (int child in indexes)
                {
                    if (child < 0 || child >= n || child == group) continue;
                    node.Children.Add(nodes[child]);
                }
            }
            if (lists.Count > 0) Add(lists[0]); // leaf options (+ self, filtered out above)
            if (lists.Count > 1) Add(lists[1]); // sub-groups
            if (lists.Count > 2) Add(lists[2]); // dependant options
        }

        // Roots are the device's top-level view options; the tree is what they reach. A handful of
        // view options are not reachable from any root (not in DLS's navigable tree) — they are left
        // out here, and the page surfaces any that are addressable under an "Ungrouped" branch.
        var roots = new List<DlsViewOptionNode>();
        var rootSeen = new HashSet<int>();
        foreach (int ri in rootIndexes)
            if (ri >= 0 && ri < n && rootSeen.Add(ri))
                roots.Add(nodes[ri]);

        var byOption = new Dictionary<OptionId, DlsViewOptionNode>();
        var visited = new HashSet<DlsViewOptionNode>();
        var stack = new Stack<DlsViewOptionNode>(roots);
        while (stack.Count > 0)
        {
            var node = stack.Pop();
            if (!visited.Add(node)) continue;
            byOption[node.Option] = node;
            foreach (var child in node.Children) stack.Push(child);
        }

        return new DlsOptionTree
        {
            DeviceTypeId = deviceTypeId,
            DeviceVersionId = deviceVersionId,
            DeviceType = deviceType,
            DeviceVersion = deviceVersion,
            DeviceVariant = deviceVariant,
            Roots = roots,
            ByOption = byOption,
        };
    }

    private static bool Flag(BitArray? bits, int index) =>
        bits is not null && index < bits.Length && bits[index];

    // ---- index tables --------------------------------------------------------------------

    // A table of (key, List<int>): an optimized count then that many (optimized key, int-list) pairs.
    private static void SkipIntListTable(FastSerializationReader reader)
    {
        int count = reader.ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
        {
            reader.ReadOptimizedInt32();
            reader.ReadIntListAny();
        }
    }

    // A table of (key, value): an optimized count then that many (optimized, optimized) pairs.
    private static void SkipIntPairTable(FastSerializationReader reader)
    {
        int count = reader.ReadOptimizedInt32();
        for (int i = 0; i < count; i++)
        {
            reader.ReadOptimizedInt32();
            reader.ReadOptimizedInt32();
        }
    }

    private static Dictionary<int, int> ReadIntPairTable(FastSerializationReader reader)
    {
        int count = reader.ReadOptimizedInt32();
        var table = new Dictionary<int, int>(count);
        for (int i = 0; i < count; i++)
        {
            int key = reader.ReadOptimizedInt32();
            table[key] = reader.ReadOptimizedInt32();
        }
        return table;
    }

    // allViewOptionGroupViewOptionIndexes: an optimized count then that many
    // (optimized group index, optimized sub-list count, that many int-lists).
    private static List<(int Group, List<List<int>> Lists)> ReadGroupViewOptionIndexes(FastSerializationReader reader)
    {
        int count = reader.ReadOptimizedInt32();
        var table = new List<(int, List<List<int>>)>(count);
        for (int i = 0; i < count; i++)
        {
            int group = reader.ReadOptimizedInt32();
            int sublistCount = reader.ReadOptimizedInt32();
            var lists = new List<List<int>>(sublistCount);
            for (int j = 0; j < sublistCount; j++)
                lists.Add(reader.ReadIntListAny() ?? new List<int>());
            table.Add((group, lists));
        }
        return table;
    }

    // ---- validaters -------------------------------------------------------

    // Advances past a validater; for a selection, returns the arguments of its choices' display text.
    private static IReadOnlyDictionary<int, IReadOnlyList<string>>? ReadValidater(FastSerializationReader reader)
    {
        var type = (ValidaterType)reader.ReadByte();
        switch (type)
        {
            case ValidaterType.DateTimeValidate:
                reader.ReadUInt32();
                reader.SkipOptimizedDateTime();
                reader.SkipOptimizedDateTime();
                reader.ReadByte();
                reader.ReadBoolean();
                break;

            case ValidaterType.NumberValidate:
                reader.ReadUInt32();
                reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadObjectArrayStrings();
                break;

            case ValidaterType.ExtendedNumberValidate: // NumberValidate + ReadString
                reader.ReadUInt32();
                reader.ReadInt32();
                reader.ReadInt32();
                reader.ReadObjectArrayStrings();
                reader.ReadString();
                break;

            case ValidaterType.SelectionValidate:
                reader.ReadUInt32();
                int phraseCount = reader.ReadOptimizedInt32();
                var arguments = new Dictionary<int, IReadOnlyList<string>>();
                for (int i = 0; i < phraseCount; i++)
                {
                    reader.ReadUInt32();                 // PhraseMapping: phrase
                    int selection = reader.ReadInt32();  //                selectionId
                    if (reader.ReadObjectArrayStrings() is { Length: > 0 } args)
                        arguments[selection] = Array.ConvertAll(args, a => a ?? "");
                }
                return arguments.Count > 0 ? arguments : null;

            case ValidaterType.StringValidate:
                reader.ReadString();
                reader.ReadString();
                reader.ReadUInt32();
                reader.ReadUInt16();
                reader.ReadObjectArrayStrings();
                break;

            default:
                throw new NotSupportedException(
                    $"ValidaterType {type} is not supported (not present in the catalog).");
        }
        return null;
    }

    // ---- view options --------------------------------------------------------------------

    private static (ViewOptionType, OptionId, DlsViewOptionKind) ReadViewOption(
        FastSerializationReader reader, ViewOptionType subtype, ushort version)
    {
        switch (subtype)
        {
            case ViewOptionType.ViewStringOption:
            {
                var id = ReadOptionBase(reader);
                reader.ReadString();                         // current value
                return (subtype, id, DlsViewOptionKind.String);
            }

            case ViewOptionType.ViewOptionGroup:
            {
                var id = ReadOptionBase(reader);
                reader.ReadString();                         // group label value (StringOption)
                return (subtype, id, DlsViewOptionKind.Group);
            }

            case ViewOptionType.ViewNumberOption:
            {
                var id = ReadOptionBase(reader);
                int current = reader.ReadOptimizedInt32();
                if (current == DefaultValueSentinel) reader.ReadInt32();
                return (subtype, id, DlsViewOptionKind.Number);
            }

            case ViewOptionType.ViewSelectionOption:
                return (subtype, ReadSelectionOption(reader, version), DlsViewOptionKind.Selection);

            case ViewOptionType.ViewFunctionOption: // FunctionOption : SelectionOption
                return (subtype, ReadSelectionOption(reader, version), DlsViewOptionKind.Function);

            case ViewOptionType.ViewBoolOptionEnabled:
            case ViewOptionType.ViewBoolOptionDisabled:
            {
                var id = ReadOptionBase(reader);            // BoolOption: base only
                if (version >= 16)
                {
                    byte b = reader.ReadByte();             // ViewBoolOption extra
                    if (b == 0xFF) { reader.ReadUInt32(); reader.ReadUInt32(); }
                }
                return (subtype, id, DlsViewOptionKind.Bool);
            }

            case ViewOptionType.ViewBinaryOption:
            {
                var id = ReadOptionBase(reader);
                if (version >= 16)
                {
                    int num = reader.ReadOptimizedInt32();
                    if (num == DefaultValueSentinel) reader.ReadByteArray();
                }
                else
                {
                    reader.ReadByteArray();
                }
                return (subtype, id, DlsViewOptionKind.Binary);
            }

            case ViewOptionType.ViewDateTimeOption:
            {
                var id = ReadOptionBase(reader);
                reader.SkipOptimizedDateTime();
                return (subtype, id, DlsViewOptionKind.DateTime);
            }

            case ViewOptionType.ExtendedViewDateTimeOption:
            {
                var id = ReadOptionBase(reader);
                reader.SkipOptimizedDateTime();             // ExtendedDateTimeOption : DateTimeOption
                reader.ReadBoolean();                       // enabled
                reader.ReadString();                        // error value
                reader.ReadOptimizedUInt32();               // ViewOption: enabled phrase
                reader.ReadOptimizedUInt32();               //             disabled phrase
                return (subtype, id, DlsViewOptionKind.DateTime);
            }

            case ViewOptionType.ViewBinaryFunctionOption:
                throw new NotSupportedException(
                    "ViewBinaryFunctionOption is not supported (not present in the catalog).");

            default:
                throw new NotSupportedException($"Unknown ViewOptionType {subtype}.");
        }
    }

    // Option base = OptionID + BatchTags (one flags byte).
    private static OptionId ReadOptionBase(FastSerializationReader reader)
    {
        var id = DlsOptionMapReader.ReadOptionId(reader);
        reader.ReadByte(); // BatchTags
        return id;
    }

    // SelectionOption : Option — base + current value + (version >= 2) raw value.
    private static OptionId ReadSelectionOption(FastSerializationReader reader, ushort version)
    {
        var id = ReadOptionBase(reader);
        reader.ReadOptimizedInt32();                 // current value
        if (version >= 2) reader.ReadOptimizedInt32(); // raw value
        return id;
    }
}
