using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet.Standalone;

// The on-disk, re-expressed form of a DLS install's device data, written by the "import from DLS"
// feature into the user's own data directory. It is NeoHub's own format — not a DSC file format — and
// it is also the shape a prebuilt catalog would ship or be served in (see SnapshotStore). The store has
// two parts:
//
//   index.json            one DeviceEntry per device: its identity (so a connected panel's header
//                         resolves to it), its display name, and a content hash (PayloadRef) of its
//                         option data.
//   blobs/<sha>.json.gz   one DevicePayload per *distinct* content, gzipped and named by its SHA-256.
//                         A model's market/approval variants share one .sec.bin and one firmware
//                         version, so their payloads are byte-identical and collapse to a single blob.
//
// A DevicePayload holds everything needed to drive the Installer Console (and live panel reads/writes)
// with the DLS install gone: the section-number command codes + each option's mapped sections, the
// typed option graph (each option's data type / value codec), and the per-option selection choices.
// Map, graph and choices are kept as separate faithful lists (not merged) so the TLink objects
// reconstruct exactly; gzip already collapses the repeated option-id bytes that a merge would remove.
//
// The label text in a payload, and the device display name in an entry, are the user's own imported
// copyrighted data, which is why the store lives in the user data directory and NeoHub ships none of
// it. DTOs are deliberately independent of the TLink record shapes, so the on-disk format does not move
// when those records change.

internal sealed class SnapshotIndex
{
    /// <summary>The current on-disk layout version. Readers accept only this; a re-import rewrites.</summary>
    // v3: each string option now carries its value encoding (SnapshotOption.Encoding) so the Installer
    // Console can decode string/phone/IP/… values; a v2 store must be re-imported to populate it.
    // v4: each payload now carries the option tree (DevicePayload.Tree) and the display text for its
    // node phrase ids (DevicePayload.Phrases), so the Installer Console shows DLS's grouping standalone;
    // a v3 store must be re-imported to populate them.
    // v5: what is needed to show and write every option as a plain value: map transforms, string padding,
    // bool states and date/time layouts; a v4 store must be re-imported to populate them.
    public const int CurrentSchemaVersion = 5;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;
    public List<DeviceEntry> Devices { get; set; } = new();
}

internal sealed class DeviceEntry
{
    public string FileName { get; set; } = "";
    public ushort DeviceTypeId { get; set; }
    public byte DeviceVersionId { get; set; }
    public string DeviceVariant { get; set; } = "";
    public string DeviceType { get; set; } = "";
    public string DeviceVersion { get; set; } = "";
    public string DeviceProtocol { get; set; } = "";
    public string? SectionNumberMapName { get; set; }
    public string? AddressMapName { get; set; }
    public string? SectionsFileName { get; set; }

    /// <summary>The device's display name from the DLS label store, when available.</summary>
    public string? Label { get; set; }

    /// <summary>SHA-256 (lower-case hex) of this device's payload blob; the key into blobs/.</summary>
    public string PayloadRef { get; set; } = "";
}

internal sealed class DevicePayload
{
    public SnapshotCommands Commands { get; set; } = new();
    public List<SnapshotMappedOption> Map { get; set; } = new();
    public List<SnapshotOption> Graph { get; set; } = new();
    public List<SnapshotChoiceSet> Choices { get; set; } = new();

    /// <summary>The device's option tree (from the ViewDevice archive); null when it had none.</summary>
    public SnapshotTree? Tree { get; set; }

    /// <summary>Display text for the tree's node phrase ids (the user's imported copyrighted labels).</summary>
    public Dictionary<uint, string> Phrases { get; set; } = new();
}

/// <summary>
/// A serialized <see cref="DlsOptionTree"/>: a flat node list with children and roots held as indexes
/// into it, so the exact grouping reconstructs (index order is a DFS from the roots).
/// </summary>
internal sealed class SnapshotTree
{
    public ushort DeviceTypeId { get; set; }
    public byte DeviceVersionId { get; set; }
    public string DeviceType { get; set; } = "";
    public string DeviceVersion { get; set; } = "";
    public string DeviceVariant { get; set; } = "";
    public List<SnapshotTreeNode> Nodes { get; set; } = new();
    /// <summary>Display-text arguments of selection choices, shared by the nodes that index into it.</summary>
    public List<Dictionary<int, IReadOnlyList<string>>> ChoiceArguments { get; set; } = new();
    public List<int> Roots { get; set; } = new();
}

internal sealed class SnapshotTreeNode
{
    public SnapshotOptionId Option { get; set; } = new();
    public DlsViewOptionKind Kind { get; set; }
    public uint Short { get; set; }
    public uint Long { get; set; }
    public IReadOnlyList<short>? Offsets { get; set; }
    /// <summary>Index into <see cref="SnapshotTree.ChoiceArguments"/>.</summary>
    public int? ChoiceArguments { get; set; }
    public bool ReadOnly { get; set; }
    public bool Hidden { get; set; }
    public List<int> Children { get; set; } = new();
}

internal sealed class SnapshotCommands
{
    public ushort Upload { get; set; }
    public ushort Download { get; set; }
    public ushort DataResponse { get; set; }
    public ushort IsDefault { get; set; }
    public ushort ResetToDefault { get; set; }
    public ushort IsDefaultResponse { get; set; }

    /// <summary>See <see cref="DlsOptionMap.SectionNumberPrefix"/>; null in a store imported before it was kept.</summary>
    public string? SectionNumberPrefix { get; set; }
}

internal sealed class SnapshotMappedOption
{
    public SnapshotOptionId Option { get; set; } = new();
    public List<SnapshotSection> Sections { get; set; } = new();
    public List<DlsByteTransform>? Transforms { get; set; }
}

internal sealed class SnapshotSection
{
    public List<ushort> SectionNumbers { get; set; } = new();
    public byte Index { get; set; }
    public byte ModuleNumber { get; set; }
    public bool Virtual { get; set; }
    public List<byte> SubSectionLengths { get; set; } = new();
    public byte Length { get; set; }
    public List<byte>? Mask { get; set; }
}

internal sealed class SnapshotOption
{
    public SnapshotOptionId Option { get; set; } = new();
    public DlsOptionDataType DataType { get; set; }
    public DlsNumberType? NumberType { get; set; }
    public DlsBoolStates? BoolStates { get; set; }
    public DlsDateTimeFormat? DateTimeFormat { get; set; }

    /// <summary>For a string option, its value encoding; null for other types (and for pre-v3 blobs).</summary>
    public SnapshotStringEncoding? Encoding { get; set; }
}

/// <summary>Serializable mirror of <see cref="DlsStringEncoding"/> (only the populated fields persist).</summary>
internal sealed class SnapshotStringEncoding
{
    public DlsEncodingKind Kind { get; set; }
    public int? CodePage { get; set; }
    public DlsNumberType? NumberType { get; set; }
    public int? NumberStyle { get; set; }
    public string? NumberFormat { get; set; }
    public Dictionary<int, string>? Lookup { get; set; }
    public List<byte>? SpecialBytes { get; set; }
    public List<char>? SpecialChars { get; set; }
    public List<SnapshotMixedSegment>? Mixed { get; set; }
    public char? Pad { get; set; }
    public bool PadLeft { get; set; }
    public bool FixedLength { get; set; }
    public bool OddLength { get; set; }
}

/// <summary>Serializable mirror of <see cref="DlsMixedSegment"/>.</summary>
internal sealed class SnapshotMixedSegment
{
    public int ByteCount { get; set; }
    public int CharCount { get; set; }
    public SnapshotStringEncoding Encoding { get; set; } = new();
}

internal sealed class SnapshotChoiceSet
{
    public SnapshotOptionId Option { get; set; } = new();
    public List<SnapshotChoice> Values { get; set; } = new();
}

internal sealed class SnapshotChoice
{
    public long Value { get; set; }
    public string Label { get; set; } = "";
}

/// <summary>A compact serialized <see cref="OptionId"/> (absent optional parts are null).</summary>
internal sealed class SnapshotOptionId
{
    public ushort C { get; set; }
    public ushort? Ci { get; set; }
    public ushort T { get; set; }
    public ushort? Ti { get; set; }
    public ushort? T2 { get; set; }
    public ushort? T2i { get; set; }
    public ushort? Pi { get; set; }
}

/// <summary>Identity key for a device: its archive type id, version byte, and variant.</summary>
internal readonly record struct DeviceKey(ushort Type, byte Version, string Variant);

/// <summary>Maps between the TLink types and the serializable snapshot DTOs.</summary>
internal static class SnapshotMapping
{
    public static DeviceKey KeyOf(DeviceEntry e) => new(e.DeviceTypeId, e.DeviceVersionId, e.DeviceVariant ?? "");
    public static DeviceKey KeyOf(DlsArchiveEntry e) => new(e.DeviceTypeId, e.DeviceVersionId, e.DeviceVariant ?? "");

    public static SnapshotOptionId ToDto(OptionId o) => new()
    {
        C = o.CategoryId,
        Ci = o.CategoryIndex,
        T = o.TypeId,
        Ti = o.TypeIndex,
        T2 = o.Type2Id,
        T2i = o.Type2Index,
        Pi = o.PartitionIndex,
    };

    public static OptionId FromDto(SnapshotOptionId d) => new()
    {
        CategoryId = d.C,
        CategoryIndex = d.Ci,
        TypeId = d.T,
        TypeIndex = d.Ti,
        Type2Id = d.T2,
        Type2Index = d.T2i,
        PartitionIndex = d.Pi,
    };

    public static DlsArchiveEntry ToEntry(DeviceEntry d) => new()
    {
        FileName = d.FileName,
        // No per-device file any more; keep a stable informational marker. Resolution is by identity.
        FilePath = $"snapshot:{d.PayloadRef}",
        DeviceTypeId = d.DeviceTypeId,
        DeviceVersionId = d.DeviceVersionId,
        DeviceVariant = d.DeviceVariant,
        DeviceType = d.DeviceType,
        DeviceVersion = d.DeviceVersion,
        DeviceProtocol = d.DeviceProtocol,
        SectionNumberMapName = d.SectionNumberMapName,
        AddressMapName = d.AddressMapName,
        SectionsFileName = d.SectionsFileName,
    };

    public static DeviceEntry ToDeviceEntry(DlsArchiveEntry e, string? label, string payloadRef) => new()
    {
        FileName = e.FileName,
        DeviceTypeId = e.DeviceTypeId,
        DeviceVersionId = e.DeviceVersionId,
        DeviceVariant = e.DeviceVariant,
        DeviceType = e.DeviceType,
        DeviceVersion = e.DeviceVersion,
        DeviceProtocol = e.DeviceProtocol,
        SectionNumberMapName = e.SectionNumberMapName,
        AddressMapName = e.AddressMapName,
        SectionsFileName = e.SectionsFileName,
        Label = label,
        PayloadRef = payloadRef,
    };

    public static SnapshotCommands ToCommands(DlsOptionMap map) => new()
    {
        Upload = map.UploadCommand,
        Download = map.DownloadCommand,
        DataResponse = map.DataResponseCommand,
        IsDefault = map.IsDefaultCommand,
        ResetToDefault = map.ResetToDefaultCommand,
        IsDefaultResponse = map.IsDefaultResponseCommand,
        SectionNumberPrefix = map.SectionNumberPrefix,
    };

    public static List<SnapshotMappedOption> ToMapOptions(DlsOptionMap map) =>
        map.Options.Select(o => new SnapshotMappedOption
        {
            Option = ToDto(o.Option),
            Sections = o.Sections.Select(ToDto).ToList(),
            Transforms = o.Transforms.Count == 0 ? null : o.Transforms.ToList(),
        }).ToList();

    public static DlsOptionMap ToOptionMap(DevicePayload p) => new()
    {
        UploadCommand = p.Commands.Upload,
        DownloadCommand = p.Commands.Download,
        DataResponseCommand = p.Commands.DataResponse,
        IsDefaultCommand = p.Commands.IsDefault,
        ResetToDefaultCommand = p.Commands.ResetToDefault,
        IsDefaultResponseCommand = p.Commands.IsDefaultResponse,
        SectionNumberPrefix = p.Commands.SectionNumberPrefix ?? "",
        Options = p.Map.Select(o => new OptionSectionMap
        {
            Option = FromDto(o.Option),
            Sections = o.Sections.Select(FromDto).ToList(),
            Transforms = o.Transforms ?? new List<DlsByteTransform>(),
        }).ToList(),
    };

    private static SnapshotSection ToDto(MappedSection s) => new()
    {
        SectionNumbers = s.SectionNumbers.ToList(),
        Index = s.Index,
        ModuleNumber = s.ModuleNumber,
        Virtual = s.Virtual,
        SubSectionLengths = s.SubSectionLengths.ToList(),
        Length = s.Length,
        Mask = s.Mask?.ToList(),
    };

    private static MappedSection FromDto(SnapshotSection s) => new()
    {
        SectionNumbers = s.SectionNumbers,
        Index = s.Index,
        ModuleNumber = s.ModuleNumber,
        Virtual = s.Virtual,
        SubSectionLengths = s.SubSectionLengths,
        Length = s.Length,
        Mask = s.Mask,
    };

    public static DlsDeviceOptions ToDeviceOptions(IEnumerable<SnapshotOption> graph) => new()
    {
        Options = graph.Select(o => new DlsOption
        {
            Option = FromDto(o.Option),
            DataType = o.DataType,
            NumberType = o.NumberType,
            Encoding = FromDto(o.Encoding),
            BoolStates = o.BoolStates,
            DateTimeFormat = o.DateTimeFormat,
        }).ToList(),
    };

    public static SnapshotOption ToDto(DlsOption o) => new()
    {
        Option = ToDto(o.Option),
        DataType = o.DataType,
        NumberType = o.NumberType,
        Encoding = ToDto(o.Encoding),
        BoolStates = o.BoolStates,
        DateTimeFormat = o.DateTimeFormat,
    };

    public static SnapshotTree ToDto(DlsOptionTree t)
    {
        // Assign each reachable node an index by a DFS from the roots (the same set as ByOption).
        var index = new Dictionary<DlsViewOptionNode, int>();
        var order = new List<DlsViewOptionNode>();
        void Visit(DlsViewOptionNode n)
        {
            if (index.ContainsKey(n)) return;
            index[n] = order.Count;
            order.Add(n);
            foreach (var c in n.Children) Visit(c);
        }
        foreach (var r in t.Roots) Visit(r);

        var dto = new SnapshotTree
        {
            DeviceTypeId = t.DeviceTypeId,
            DeviceVersionId = t.DeviceVersionId,
            DeviceType = t.DeviceType,
            DeviceVersion = t.DeviceVersion,
            DeviceVariant = t.DeviceVariant,
            Roots = t.Roots.Select(r => index[r]).ToList(),
        };
        var pool = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        int? PoolIndex(IReadOnlyDictionary<int, IReadOnlyList<string>>? arguments)
        {
            if (arguments is null) return null;
            if (!pool.TryGetValue(arguments, out int at))
            {
                pool[arguments] = at = dto.ChoiceArguments.Count;
                dto.ChoiceArguments.Add(arguments.ToDictionary(kv => kv.Key, kv => kv.Value));
            }
            return at;
        }
        foreach (var n in order)
            dto.Nodes.Add(new SnapshotTreeNode
            {
                Option = ToDto(n.Option),
                Kind = n.Kind,
                Short = n.ShortPhraseId,
                Long = n.LongPhraseId,
                Offsets = n.LabelOffsets,
                ChoiceArguments = PoolIndex(n.ChoiceArguments),
                ReadOnly = n.ReadOnly,
                Hidden = n.Hidden,
                Children = n.Children.Select(c => index[c]).ToList(),
            });
        return dto;
    }

    public static DlsOptionTree FromDto(SnapshotTree t)
    {
        var nodes = t.Nodes.Select(d => new DlsViewOptionNode
        {
            Option = FromDto(d.Option),
            Kind = d.Kind,
            ShortPhraseId = d.Short,
            LongPhraseId = d.Long,
            LabelOffsets = d.Offsets,
            ChoiceArguments = d.ChoiceArguments is { } at && at >= 0 && at < t.ChoiceArguments.Count ? t.ChoiceArguments[at] : null,
            ReadOnly = d.ReadOnly,
            Hidden = d.Hidden,
        }).ToList();

        for (int i = 0; i < t.Nodes.Count; i++)
            foreach (var ci in t.Nodes[i].Children)
                if (ci >= 0 && ci < nodes.Count)
                    nodes[i].Children.Add(nodes[ci]);

        var roots = t.Roots.Where(r => r >= 0 && r < nodes.Count).Select(r => nodes[r]).ToList();
        var byOption = new Dictionary<OptionId, DlsViewOptionNode>();
        foreach (var n in nodes) byOption[n.Option] = n;

        return new DlsOptionTree
        {
            DeviceTypeId = t.DeviceTypeId,
            DeviceVersionId = t.DeviceVersionId,
            DeviceType = t.DeviceType,
            DeviceVersion = t.DeviceVersion,
            DeviceVariant = t.DeviceVariant,
            Roots = roots,
            ByOption = byOption,
        };
    }

    public static SnapshotStringEncoding? ToDto(DlsStringEncoding? e) => e is null ? null : new()
    {
        Kind = e.Kind,
        CodePage = e.CodePage,
        NumberType = e.NumberType,
        NumberStyle = e.NumberStyle,
        NumberFormat = e.NumberFormat,
        Lookup = e.Lookup?.ToDictionary(kv => kv.Key, kv => kv.Value),
        SpecialBytes = e.SpecialBytes?.ToList(),
        SpecialChars = e.SpecialChars?.ToList(),
        Mixed = e.Mixed?.Select(m => new SnapshotMixedSegment
        {
            ByteCount = m.ByteCount,
            CharCount = m.CharCount,
            Encoding = ToDto(m.Encoding)!,
        }).ToList(),
        Pad = e.Pad,
        PadLeft = e.PadLeft,
        FixedLength = e.FixedLength,
        OddLength = e.OddLength,
    };

    public static DlsStringEncoding? FromDto(SnapshotStringEncoding? d) => d is null ? null : new()
    {
        Kind = d.Kind,
        CodePage = d.CodePage,
        NumberType = d.NumberType,
        NumberStyle = d.NumberStyle,
        NumberFormat = d.NumberFormat,
        Lookup = d.Lookup,
        SpecialBytes = d.SpecialBytes,
        SpecialChars = d.SpecialChars,
        Mixed = d.Mixed?.Select(m => new DlsMixedSegment(m.ByteCount, m.CharCount, FromDto(m.Encoding)!)).ToList(),
        Pad = d.Pad,
        PadLeft = d.PadLeft,
        FixedLength = d.FixedLength,
        OddLength = d.OddLength,
    };
}
