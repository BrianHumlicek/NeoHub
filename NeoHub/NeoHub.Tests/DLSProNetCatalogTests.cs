using Microsoft.Extensions.Logging.Abstractions;
using NeoHub.Services.DLSProNet.Catalog;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// The DLSProNet parameter-catalog seam: the protocol-neutral model, the JSON bundle
/// loader, and the source provider's fall-through. These pin the shape the service layer
/// depends on, independent of how a catalog is sourced (DLS install vs shipped bundle).
/// </summary>
public class DLSProNetCatalogTests
{
    private const string SampleJson = """
    {
      "schemaVersion": 1,
      "deviceTypeId": "0059",
      "deviceVersion": "13",
      "options": [
        { "optionId": "System.FirmwareVersion", "section": 0, "address": 0, "length": 4,
          "dataType": "Version", "group": "System", "label": "Firmware Version", "readOnly": true },
        { "optionId": "Zone.001.Definition", "section": 1, "address": 0, "length": 1,
          "dataType": "Enumerated", "group": "Zones/Zone 001", "label": "Zone Definition",
          "enum": { "0": "Null Zone", "1": "Delay 1", "4": "Interior" }, "min": 0, "max": 255 },
        { "optionId": "IPModule.RemoteFirmwareUpgradeEnabled", "section": 851, "address": 10,
          "length": 1, "dataType": "Bool", "group": "System/Communications" }
      ]
    }
    """;

    private static string WriteTempCatalog(string fileName, string json)
    {
        var dir = Path.Combine(Path.GetTempPath(), "neohub-catalog-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), json);
        return dir;
    }

    [Fact]
    public async Task BundledSource_loads_catalog_and_resolves_options()
    {
        var dir = WriteTempCatalog("0059_13.json", SampleJson);
        var source = new BundledCatalogSource(dir, NullLogger<BundledCatalogSource>.Instance);

        var catalog = await source.TryLoadAsync("0059", "13");

        Assert.NotNull(catalog);
        Assert.Equal("0059", catalog!.DeviceTypeId);
        Assert.Equal("13", catalog.DeviceVersion);
        Assert.Equal(3, catalog.Options.Count);

        Assert.True(catalog.TryGetOption("Zone.001.Definition", out var zone));
        Assert.Equal(1, zone.Section);
        Assert.Equal(CatalogDataType.Enumerated, zone.DataType);
        Assert.NotNull(zone.EnumValues);
        Assert.Equal("Interior", zone.EnumValues![4]);

        Assert.True(catalog.TryGetOption("System.FirmwareVersion", out var fw));
        Assert.True(fw.ReadOnly);
        Assert.Equal(CatalogDataType.Version, fw.DataType);
    }

    [Fact]
    public async Task BundledSource_lookup_is_case_insensitive_on_option_id()
    {
        var dir = WriteTempCatalog("0059_13.json", SampleJson);
        var source = new BundledCatalogSource(dir, NullLogger<BundledCatalogSource>.Instance);

        var catalog = await source.TryLoadAsync("0059", "13");

        Assert.True(catalog!.TryGetOption("zone.001.definition", out _));
    }

    [Fact]
    public async Task BundledSource_falls_back_to_versionless_file()
    {
        var dir = WriteTempCatalog("0059.json", SampleJson);
        var source = new BundledCatalogSource(dir, NullLogger<BundledCatalogSource>.Instance);

        // Requesting a specific version with only a versionless file present still resolves.
        var catalog = await source.TryLoadAsync("0059", "99");

        Assert.NotNull(catalog);
        Assert.Equal(3, catalog!.Options.Count);
    }

    [Fact]
    public async Task BundledSource_returns_null_when_device_absent()
    {
        var dir = WriteTempCatalog("0059_13.json", SampleJson);
        var source = new BundledCatalogSource(dir, NullLogger<BundledCatalogSource>.Instance);

        Assert.Null(await source.TryLoadAsync("9999", "01"));
    }

    [Fact]
    public void Catalog_groups_enumerate_and_filter()
    {
        var catalog = new ParameterCatalog("0059", "13", new[]
        {
            new CatalogOption { OptionId = "a", GroupPath = "G1" },
            new CatalogOption { OptionId = "b", GroupPath = "G1" },
            new CatalogOption { OptionId = "c", GroupPath = "G2" },
        });

        Assert.Equal(2, catalog.GroupPaths.Count);
        Assert.Equal(2, catalog.OptionsInGroup("G1").Count);
        Assert.Single(catalog.OptionsInGroup("G2"));
        Assert.Empty(catalog.OptionsInGroup("missing"));
    }

    [Fact]
    public void Catalog_rejects_duplicate_option_ids()
    {
        Assert.Throws<ArgumentException>(() => new ParameterCatalog("0059", "13", new[]
        {
            new CatalogOption { OptionId = "dup" },
            new CatalogOption { OptionId = "dup" },
        }));
    }

    [Fact]
    public async Task Provider_falls_through_to_bundled_when_install_source_has_nothing()
    {
        var dir = WriteTempCatalog("0059_13.json", SampleJson);
        var sources = new ICatalogSource[]
        {
            new DlsInstallCatalogSource(archivesDirectory: null, NullLogger<DlsInstallCatalogSource>.Instance),
            new BundledCatalogSource(dir, NullLogger<BundledCatalogSource>.Instance),
        };
        var provider = new ParameterCatalogProvider(sources, NullLogger<ParameterCatalogProvider>.Instance);

        var catalog = await provider.GetCatalogAsync("0059", "13");

        Assert.NotNull(catalog);
        Assert.Equal(3, catalog!.Options.Count);
    }

    [Fact]
    public async Task Provider_returns_null_when_no_source_has_the_device()
    {
        var sources = new ICatalogSource[]
        {
            new DlsInstallCatalogSource(archivesDirectory: null, NullLogger<DlsInstallCatalogSource>.Instance),
        };
        var provider = new ParameterCatalogProvider(sources, NullLogger<ParameterCatalogProvider>.Instance);

        Assert.Null(await provider.GetCatalogAsync("0059", "13"));
    }
}
