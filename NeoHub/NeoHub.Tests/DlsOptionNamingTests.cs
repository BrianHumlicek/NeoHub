using DSC.TLink.DLSProNet;
using NeoHub.Services.DLSProNet.Catalog;
using Xunit;

namespace NeoHub.Tests;

/// <summary>
/// The DLSProNet structural naming service: turning an <see cref="OptionId"/>'s numeric
/// category/type ids into readable names, and decoding selection values. All inputs here are
/// synthetic — the real bundled tables carry DSC's enum identifiers and are not reproduced.
/// </summary>
public class DlsOptionNamingTests
{
    private static DlsOptionNaming Build() => new(
        categories: new Dictionary<ushort, string> { [10] = "Partition", [2] = "Zone" },
        types: new Dictionary<ushort, string> { [4] = "Label", [40] = "CommandOutputLabel2", [7] = "Definition" },
        selections: new Dictionary<string, IReadOnlyDictionary<int, string>>
        {
            ["ZoneDefinition"] = new Dictionary<int, string> { [0] = "NullZone", [1] = "Delay1", [4] = "Interior" },
        });

    [Fact]
    public void Describe_uses_category_and_type_names_with_indices()
    {
        var naming = Build();
        var option = new OptionId { CategoryId = 2, CategoryIndex = 5, TypeId = 7 };

        Assert.Equal("Zone 5 · Definition", naming.Describe(option));
    }

    [Fact]
    public void Describe_humanizes_camelcase_and_trailing_digits()
    {
        var naming = Build();
        var option = new OptionId { CategoryId = 10, TypeId = 40, PartitionIndex = 1, TypeIndex = 2 };

        Assert.Equal("Partition · Command Output Label 2 2 (partition 1)", naming.Describe(option));
    }

    [Fact]
    public void Describe_falls_back_to_numeric_for_unknown_ids()
    {
        var naming = Build();
        var option = new OptionId { CategoryId = 999, TypeId = 888 };

        Assert.Equal("Category 999 · Type 888", naming.Describe(option));
    }

    [Fact]
    public void Selection_resolves_value_names_and_unknown_enum_is_null()
    {
        var naming = Build();

        var zoneDef = naming.Selection("ZoneDefinition");
        Assert.NotNull(zoneDef);
        Assert.Equal("Delay1", zoneDef![1]);
        Assert.Null(naming.Selection("NoSuchEnum"));
    }

    [Fact]
    public void Load_reads_tables_from_directory()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neohub-naming-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "categories.json"), """{ "2": "Zone" }""");
        File.WriteAllText(Path.Combine(dir, "types.json"), """{ "7": "Definition" }""");
        File.WriteAllText(Path.Combine(dir, "selections.json"),
            """{ "ZoneDefinition": { "0": "NullZone", "1": "Delay1" } }""");

        var naming = DlsOptionNaming.Load(dir);

        Assert.Equal("Zone · Definition", naming.Describe(new OptionId { CategoryId = 2, TypeId = 7 }));
        Assert.Equal("Delay1", naming.Selection("ZoneDefinition")![1]);
    }

    [Fact]
    public void Load_tolerates_missing_tables()
    {
        var dir = Path.Combine(Path.GetTempPath(), "neohub-naming-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        var naming = DlsOptionNaming.Load(dir);

        // No tables → numeric fallback, no throw.
        Assert.Equal("Category 2 · Type 7", naming.Describe(new OptionId { CategoryId = 2, TypeId = 7 }));
        Assert.Empty(naming.SelectionEnumNames);
    }
}
