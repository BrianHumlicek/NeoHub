using DSC.TLink;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet.Modules;

/// <summary>What a device on the connection is.</summary>
public enum DlsDeviceRole { Communicator, Panel }

/// <summary>
/// A device with its own option store on the connection, identified from the header it sent:
/// <see cref="Match"/> is its archive (null when none has its type) and <see cref="Transport"/> is how
/// its options are reached.
/// </summary>
public sealed record DlsConnectedDevice(
    DlsDeviceRole Role, DeviceHeader Header, DlsArchiveMatch? Match, DlsOptionTransport Transport);

/// <summary>
/// A place in a panel's option map for a module on its bus (keypad 3, zone expander 1, …): the module's
/// option type and its 1-based number, or 0 for a module there can be only one of.
/// </summary>
public sealed record DlsModuleSlot(ushort TypeId, ushort Index);

/// <summary>
/// What the panel reports for a slot. <see cref="Installed"/> is null when the panel did not answer for
/// it. <see cref="ModelCode"/> is the raw byte; its meaning is not decoded.
/// </summary>
public sealed record DlsModuleStatus(DlsModuleSlot Slot, bool? Installed, byte? ModelCode, string? Firmware);

/// <summary>Reads a set of options; options the device rejects are absent from the result.</summary>
public delegate Task<Result<IReadOnlyDictionary<OptionId, byte[]>>> DlsOptionBatchReader(
    IEnumerable<OptionId> options, CancellationToken ct);

/// <summary>
/// Works out what a connection reaches, with nothing chosen by the user. The devices identify themselves:
/// the communicator in the header that opens the connection, and the panel behind it in the header it
/// returns through the relay. The panel then lists its own modules: its option map has an <c>Enrolled</c>
/// option for every module slot. Keypads, expanders and the like have no archive of their own on a Neo
/// panel; their parameters are part of the panel's map.
/// </summary>
public static class DlsModuleDiscovery
{
    // OptionCategory ids (Catalogs/Dls/categories.json).
    private const ushort KeypadCategory = 13;
    private const ushort WirelessModuleCategory = 14;
    private const ushort ModuleCategory = 22;
    private const ushort AudioCategory = 34;

    // OptionCategory.Type ids (Catalogs/Dls/types.json).
    private const ushort KeypadType = 86;
    private const ushort AudioModuleType = 391;
    private const ushort WirelessZoneExpanderType = 394;
    private const ushort EnrolledType = 1497;
    private const ushort FirmwareVersionType = 1735;
    private const ushort ModelNumberType = 5297;

    /// <summary>
    /// The devices with their own option store, panel first. <paramref name="panel"/> is the relayed
    /// header, or null when the panel did not answer.
    /// </summary>
    public static IReadOnlyList<DlsConnectedDevice> IdentifyDevices(
        DeviceHeader connected, DeviceHeader? panel, IDlsArchiveIndex archives)
    {
        ArgumentNullException.ThrowIfNull(connected);
        ArgumentNullException.ThrowIfNull(archives);

        var devices = new List<DlsConnectedDevice>();
        if (panel is not null)
            devices.Add(new(DlsDeviceRole.Panel, panel, archives.ResolveBest(panel), DlsOptionTransport.PanelTunnel));

        // The same type twice is one device answering both ways, not a communicator with a panel behind it.
        if (panel is null || panel.DeviceType != connected.DeviceType)
            devices.Add(new(DlsDeviceRole.Communicator, connected, archives.ResolveBest(connected),
                DlsOptionTransport.CommunicatorDirect));
        return devices;
    }

    /// <summary>Every module slot the map defines, installed or not, in map type and number order.</summary>
    public static IReadOnlyList<DlsModuleSlot> FindSlots(DlsOptionMap map) =>
        map.Options
            .Where(o => o.Option.CategoryId == ModuleCategory && o.Option.Type2Id == EnrolledType)
            .Select(o => new DlsModuleSlot(o.Option.TypeId, o.Option.TypeIndex ?? 0))
            .Distinct()
            .OrderBy(s => s.TypeId).ThenBy(s => s.Index)
            .ToList();

    /// <summary>
    /// The slot an option belongs to, or null when it belongs to the device itself. Besides the module's
    /// own status options, a keypad owns its keypad programming, and the wireless and audio modules own
    /// the wireless-device and audio programming.
    /// </summary>
    public static DlsModuleSlot? OwnerOf(OptionId option, IReadOnlySet<DlsModuleSlot> slots)
    {
        DlsModuleSlot? owner = option.CategoryId switch
        {
            ModuleCategory => new(option.TypeId, option.TypeIndex ?? 0),
            KeypadCategory => new(KeypadType, option.CategoryIndex ?? 0),
            WirelessModuleCategory => new(WirelessZoneExpanderType, 0),
            AudioCategory => new(AudioModuleType, 0),
            _ => null,
        };
        return owner is not null && slots.Contains(owner) ? owner : null;
    }

    /// <summary>
    /// Ask the panel which slots hold a module, then for the installed ones' model and firmware. Fails
    /// only when the link does.
    /// </summary>
    public static async Task<Result<IReadOnlyList<DlsModuleStatus>>> ReadModulesAsync(
        DlsOptionMap map, DlsOptionBatchReader read, CancellationToken ct = default)
    {
        var slots = FindSlots(map);
        if (slots.Count == 0)
            return Result<IReadOnlyList<DlsModuleStatus>>.Ok(Array.Empty<DlsModuleStatus>());

        var fields = new Dictionary<(DlsModuleSlot Slot, ushort Field), OptionSectionMap>();
        foreach (var o in map.Options)
        {
            if (o.Option.CategoryId == ModuleCategory
                && o.Option.Type2Id is EnrolledType or FirmwareVersionType or ModelNumberType)
                fields.TryAdd((new(o.Option.TypeId, o.Option.TypeIndex ?? 0), o.Option.Type2Id!.Value), o);
        }

        var enrolled = await read(slots.Select(s => fields[(s, EnrolledType)].Option), ct);
        if (enrolled.IsFailure)
            return Result<IReadOnlyList<DlsModuleStatus>>.Fail(enrolled.Error!.Value);

        bool? IsInstalled(DlsModuleSlot slot)
        {
            var field = fields[(slot, EnrolledType)];
            return enrolled.Value.TryGetValue(field.Option, out var value) ? field.AnyBitSet(value) : null;
        }

        var details = await read(
            from slot in slots
            where IsInstalled(slot) == true
            from field in new[] { ModelNumberType, FirmwareVersionType }
            where fields.ContainsKey((slot, field))
            select fields[(slot, field)].Option, ct);
        if (details.IsFailure)
            return Result<IReadOnlyList<DlsModuleStatus>>.Fail(details.Error!.Value);

        byte[]? Detail(DlsModuleSlot slot, ushort field) =>
            fields.TryGetValue((slot, field), out var o) && details.Value.TryGetValue(o.Option, out var value)
                ? value : null;

        return Result<IReadOnlyList<DlsModuleStatus>>.Ok(slots
            .Select(s => new DlsModuleStatus(s, IsInstalled(s),
                Detail(s, ModelNumberType) is { Length: > 0 } model ? model[0] : null,
                FormatFirmware(Detail(s, FirmwareVersionType))))
            .ToList());
    }

    /// <summary>Four version bytes as DLS shows them: <c>01-1E-01-04</c> is <c>1.30.01.04</c>.</summary>
    public static string? FormatFirmware(byte[]? value) =>
        value is { Length: 4 } ? $"{value[0]}.{value[1]:00}.{value[2]:00}.{value[3]:00}" : null;
}
