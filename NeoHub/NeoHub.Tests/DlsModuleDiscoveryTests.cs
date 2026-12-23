using DSC.TLink;
using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet;
using NeoHub.Services.DLSProNet.Modules;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// Automatic discovery: which devices a connection reaches, which modules the panel reports, and which
/// module an option belongs to. The keypad reply bytes are those a real HS2032 returned.
/// </summary>
public class DlsModuleDiscoveryTests
{
    private const ushort Keypad = 86, Wireless = 394, Communicator = 396;
    private const ushort Enrolled = 1497, Firmware = 1735, Model = 5297;

    private sealed class Header : DeviceHeader
    {
        public Header(ushort type, byte version) { DeviceType = type; SoftwareVersion = version; }
    }

    private sealed class Archives : IDlsArchiveIndex
    {
        public IReadOnlyList<DlsArchiveEntry> Entries { get; } = new[] { Entry(0x0120, 0x13), Entry(0x0329, 0x54) };
        public IReadOnlyList<DlsArchiveEntry> FindCandidates(ushort type) => DlsArchiveIndex.FindCandidates(Entries, type);
        public DlsArchiveMatch? ResolveBest(DeviceHeader header) => DlsArchiveIndex.ResolveBest(Entries, header);
        public Task<DlsOptionMap?> LoadSectionMapAsync(DlsArchiveEntry e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DlsDeviceOptions?> LoadDeviceOptionsAsync(DlsArchiveEntry e, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<DlsOptionTree?> LoadOptionTreeAsync(DlsArchiveEntry e, CancellationToken ct = default) => throw new NotSupportedException();

        private static DlsArchiveEntry Entry(ushort type, byte version) => new()
        {
            FileName = "f", FilePath = "f", DeviceTypeId = type, DeviceVersionId = version, DeviceVariant = "",
            DeviceType = "t", DeviceVersion = "v", DeviceProtocol = "p",
        };
    }

    [Fact]
    public void Identifies_the_panel_and_the_communicator_from_their_own_headers()
    {
        var devices = DlsModuleDiscovery.IdentifyDevices(new Header(0x0329, 0x54), new Header(0x0120, 0x13), new Archives());

        Assert.Collection(devices,
            d =>
            {
                Assert.Equal(DlsDeviceRole.Panel, d.Role);
                Assert.Equal(DlsOptionTransport.PanelTunnel, d.Transport);
                Assert.Equal(0x0120, d.Match!.Entry.DeviceTypeId);
            },
            d =>
            {
                Assert.Equal(DlsDeviceRole.Communicator, d.Role);
                Assert.Equal(DlsOptionTransport.CommunicatorDirect, d.Transport);
                Assert.Equal(0x0329, d.Match!.Entry.DeviceTypeId);
            });
    }

    [Fact]
    public void Shows_only_the_communicator_when_the_panel_did_not_answer()
    {
        var device = Assert.Single(DlsModuleDiscovery.IdentifyDevices(new Header(0x0329, 0x54), null, new Archives()));
        Assert.Equal(DlsDeviceRole.Communicator, device.Role);
    }

    [Fact]
    public void Keeps_a_device_that_has_no_archive()
    {
        var devices = DlsModuleDiscovery.IdentifyDevices(new Header(0x0329, 0x54), new Header(0x7777, 1), new Archives());
        Assert.Equal(2, devices.Count);
        Assert.Null(devices[0].Match);
    }

    private static OptionId Field(ushort type, ushort? index, ushort field) =>
        new() { CategoryId = 22, TypeId = type, TypeIndex = index, Type2Id = field, Type2Index = 0 };

    private static OptionSectionMap Section(OptionId option, byte length, byte[]? mask = null) => new()
    {
        Option = option,
        Sections = new[] { new MappedSection { SectionNumbers = new ushort[] { 9000 }, Length = length, Mask = mask } },
    };

    private static DlsOptionMap Map() => new()
    {
        UploadCommand = 0xF1, DownloadCommand = 0xF2, DataResponseCommand = 0xF1,
        IsDefaultCommand = 0, ResetToDefaultCommand = 0, IsDefaultResponseCommand = 0,
        Options = new[]
        {
            Section(Field(Keypad, 2, Enrolled), 1), Section(Field(Keypad, 2, Firmware), 4),
            Section(Field(Keypad, 1, Enrolled), 1), Section(Field(Keypad, 1, Model), 1), Section(Field(Keypad, 1, Firmware), 4),
            Section(Field(Wireless, null, Enrolled), 1),
            Section(Field(Communicator, null, Enrolled), 1, new byte[] { 0x10 }),
            Section(new OptionId { CategoryId = 7, TypeId = 4 }, 1),
        },
    };

    [Fact]
    public async Task Reports_installed_absent_and_unanswered_slots_with_details_of_the_installed()
    {
        var panel = new Dictionary<OptionId, byte[]>
        {
            [Field(Keypad, 1, Enrolled)] = new byte[] { 0x59 },
            [Field(Keypad, 1, Model)] = new byte[] { 0x59 },
            [Field(Keypad, 1, Firmware)] = new byte[] { 0x01, 0x1E, 0x01, 0x04 },
            [Field(Keypad, 2, Enrolled)] = new byte[] { 0x00 },
            [Field(Communicator, null, Enrolled)] = new byte[] { 0xEF }, // every bit but its own
        };
        var asked = new List<OptionId>();

        var result = await DlsModuleDiscovery.ReadModulesAsync(Map(), (options, _) =>
        {
            var list = options.ToList();
            asked.AddRange(list);
            return Task.FromResult(Result<IReadOnlyDictionary<OptionId, byte[]>>.Ok(
                list.Where(panel.ContainsKey).ToDictionary(o => o, o => panel[o])));
        });

        Assert.Equal(new[]
        {
            new DlsModuleStatus(new(Keypad, 1), true, 0x59, "1.30.01.04"),
            new DlsModuleStatus(new(Keypad, 2), false, null, null),
            new DlsModuleStatus(new(Wireless, 0), null, null, null),
            new DlsModuleStatus(new(Communicator, 0), false, null, null),
        }, result.Value);
        Assert.DoesNotContain(Field(Keypad, 2, Firmware), asked);
    }

    [Fact]
    public async Task Fails_when_the_link_is_lost()
    {
        var result = await DlsModuleDiscovery.ReadModulesAsync(Map(), (_, _) =>
            Task.FromResult(Result<IReadOnlyDictionary<OptionId, byte[]>>.Fail(TLinkErrorCode.Disconnected, "gone")));
        Assert.True(result.IsFailure);
    }

    [Theory]
    [InlineData(22, null, Keypad, 1, Keypad, 1)]      // a keypad's own status
    [InlineData(13, 1, 4, null, Keypad, 1)]           // keypad 1's programming
    [InlineData(14, null, 5, null, Wireless, 0)]      // wireless devices
    public void Options_belong_to_their_module(int category, int? categoryIndex, int type, int? typeIndex, int ownerType, int ownerIndex)
    {
        var slots = DlsModuleDiscovery.FindSlots(Map()).ToHashSet();
        Assert.Equal(new DlsModuleSlot((ushort)ownerType, (ushort)ownerIndex),
            DlsModuleDiscovery.OwnerOf(Option(category, categoryIndex, type, typeIndex), slots));
    }

    [Theory]
    [InlineData(2, 1, 4, null)]       // a zone
    [InlineData(13, 9, 4, null)]      // a keypad the panel has no slot for
    [InlineData(34, null, 4, null)]   // audio, on a panel without an audio slot
    public void Other_options_belong_to_the_panel(int category, int? categoryIndex, int type, int? typeIndex)
    {
        var slots = DlsModuleDiscovery.FindSlots(Map()).ToHashSet();
        Assert.Null(DlsModuleDiscovery.OwnerOf(Option(category, categoryIndex, type, typeIndex), slots));
    }

    private static OptionId Option(int category, int? categoryIndex, int type, int? typeIndex) => new()
    {
        CategoryId = (ushort)category, CategoryIndex = (ushort?)categoryIndex,
        TypeId = (ushort)type, TypeIndex = (ushort?)typeIndex,
    };
}
