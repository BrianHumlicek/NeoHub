using System.Text;
using System.Text.Json;
using DSC.TLink.DLSProNet;
using Microsoft.Extensions.Logging;

namespace NeoHub.Services.DLSProNet.Catalog;

/// <summary>
/// Resolves a DLSProNet <see cref="OptionId"/>'s numeric identifiers to their structural
/// names, so an option can be shown as, say, <c>Partition 1 · Label</c> instead of the raw
/// <c>C10 / T4</c> form. Backed by the bundled enum tables under <c>Catalogs/Dls</c>
/// (<c>categories.json</c>, <c>types.json</c>, <c>selections.json</c>).
///
/// These are re-expressed functional facts — the programmatic enum member names from DSC's
/// <c>Tyco.TSP.Options</c> assembly — not the installer-facing label text (which comes from
/// the Translations subsystem and is read at runtime from the user's own install, never
/// bundled). See <c>Catalogs/Dls/README.md</c>.
/// </summary>
public interface IDlsOptionNaming
{
    /// <summary>Category name for a <see cref="OptionId.CategoryId"/>, or null if unknown.</summary>
    string? CategoryName(ushort categoryId);

    /// <summary>Type name for a <see cref="OptionId.TypeId"/> / <see cref="OptionId.Type2Id"/>, or null.</summary>
    string? TypeName(ushort typeId);

    /// <summary>
    /// A human, structural description of an option, e.g. <c>Zone 5 · Definition</c> or
    /// <c>Partition 1 · Command Output Label 2</c>. Falls back to numeric parts when a name
    /// is unknown, so it is always non-empty.
    /// </summary>
    string Describe(OptionId option);

    /// <summary>
    /// The value→member-name map for a named DSC selection enum (e.g. <c>"ZoneDefinition"</c>),
    /// or null when that enum is not present. Keys are the integer option values.
    /// </summary>
    IReadOnlyDictionary<int, string>? Selection(string enumName);

    /// <summary>The names of every selection enum available (for diagnostics / wiring).</summary>
    IReadOnlyCollection<string> SelectionEnumNames { get; }
}

/// <inheritdoc cref="IDlsOptionNaming"/>
public sealed class DlsOptionNaming : IDlsOptionNaming
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly IReadOnlyDictionary<ushort, string> _categories;
    private readonly IReadOnlyDictionary<ushort, string> _types;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> _selections;

    /// <summary>Construct directly from in-memory tables (used by tests).</summary>
    public DlsOptionNaming(
        IReadOnlyDictionary<ushort, string> categories,
        IReadOnlyDictionary<ushort, string> types,
        IReadOnlyDictionary<string, IReadOnlyDictionary<int, string>> selections)
    {
        _categories = categories ?? throw new ArgumentNullException(nameof(categories));
        _types = types ?? throw new ArgumentNullException(nameof(types));
        _selections = selections ?? throw new ArgumentNullException(nameof(selections));
    }

    /// <summary>
    /// Load the bundled tables from <paramref name="directory"/> (the <c>Catalogs/Dls</c> folder).
    /// Missing or unreadable files degrade to empty tables, so <see cref="Describe"/> still works
    /// (falling back to numeric parts).
    /// </summary>
    public static DlsOptionNaming Load(string directory, ILogger? log = null)
    {
        var categories = LoadUShortMap(directory, "categories.json", log);
        var types = LoadUShortMap(directory, "types.json", log);
        var selections = LoadSelections(directory, "selections.json", log);
        return new DlsOptionNaming(categories, types, selections);
    }

    public string? CategoryName(ushort categoryId) =>
        _categories.TryGetValue(categoryId, out var name) ? name : null;

    public string? TypeName(ushort typeId) =>
        _types.TryGetValue(typeId, out var name) ? name : null;

    public IReadOnlyCollection<string> SelectionEnumNames => (IReadOnlyCollection<string>)_selections.Keys;

    public IReadOnlyDictionary<int, string>? Selection(string enumName) =>
        enumName is not null && _selections.TryGetValue(enumName, out var map) ? map : null;

    public string Describe(OptionId option)
    {
        var sb = new StringBuilder();
        sb.Append(CategoryName(option.CategoryId) ?? $"Category {option.CategoryId}");
        if (option.CategoryIndex is { } ci && ci != 0)
            sb.Append(' ').Append(ci);

        sb.Append(" · ").Append(Humanize(TypeName(option.TypeId)) ?? $"Type {option.TypeId}");
        if (option.TypeIndex is { } ti && ti != 0)
            sb.Append(' ').Append(ti);

        if (option.Type2Id is { } t2 && t2 != 0)
        {
            sb.Append(" / ").Append(Humanize(TypeName(t2)) ?? $"Type {t2}");
            if (option.Type2Index is { } t2i && t2i != 0)
                sb.Append(' ').Append(t2i);
        }

        if (option.PartitionIndex is { } pi && pi != 0)
            sb.Append(" (partition ").Append(pi).Append(')');

        return sb.ToString();
    }

    /// <summary>Insert spaces at camel-case boundaries so <c>CommandOutputLabel2</c> reads as
    /// <c>Command Output Label 2</c>. A light touch — the identifier is still recognizable.</summary>
    internal static string? Humanize(string? name)
    {
        if (string.IsNullOrEmpty(name))
            return name;

        var sb = new StringBuilder(name.Length + 8);
        for (int i = 0; i < name.Length; i++)
        {
            char c = name[i];
            if (i > 0 &&
                (char.IsUpper(c) && !char.IsUpper(name[i - 1]) ||
                 char.IsDigit(c) && !char.IsDigit(name[i - 1])))
                sb.Append(' ');
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static Dictionary<ushort, string> LoadUShortMap(string directory, string file, ILogger? log)
    {
        var result = new Dictionary<ushort, string>();
        var path = Path.Combine(directory, file);
        if (!File.Exists(path))
        {
            log?.LogWarning("DLS naming table {Path} not found; names from it will be numeric.", path);
            return result;
        }
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(path), JsonOptions);
            if (raw is not null)
                foreach (var (key, value) in raw)
                    if (ushort.TryParse(key, out var id))
                        result[id] = value;
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log?.LogWarning(ex, "Failed to read DLS naming table {Path}.", path);
        }
        return result;
    }

    private static Dictionary<string, IReadOnlyDictionary<int, string>> LoadSelections(string directory, string file, ILogger? log)
    {
        var result = new Dictionary<string, IReadOnlyDictionary<int, string>>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(directory, file);
        if (!File.Exists(path))
        {
            log?.LogWarning("DLS selection table {Path} not found.", path);
            return result;
        }
        try
        {
            var raw = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(
                File.ReadAllText(path), JsonOptions);
            if (raw is not null)
                foreach (var (enumName, values) in raw)
                {
                    var map = new Dictionary<int, string>();
                    foreach (var (key, value) in values)
                        if (int.TryParse(key, out var v))
                            map[v] = value;
                    result[enumName] = map;
                }
        }
        catch (Exception ex) when (ex is JsonException or IOException)
        {
            log?.LogWarning(ex, "Failed to read DLS selection table {Path}.", path);
        }
        return result;
    }
}
