using System.Globalization;
using System.Text.RegularExpressions;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// Fills in the numbered placeholders of DLS display text, the way DLS does: a stored phrase such as
/// <c>Zone Label Line {1}</c> or <c>{0} Delay {1}</c> is a template, and shown as it stands two
/// different things can read the same.
/// </summary>
internal static partial class DlsPhraseText
{
    /// <summary>
    /// An option's display name. Its arguments are the option's own category, type, second type and
    /// partition index, each shifted by the offset stored with the description. Arguments from 4 up are
    /// the current text of other options (a partition's label, say); those are left out.
    /// </summary>
    public static string ForOption(string template, DlsViewOptionNode node)
    {
        var id = node.Option;
        int[] indexes = { id.CategoryIndex ?? 0, id.TypeIndex ?? 0, id.Type2Index ?? 0, id.PartitionIndex ?? 0 };
        if (node.LabelOffsets is { Count: <= 4 } offsets)
            for (int i = 0; i < offsets.Count; i++)
                indexes[i] += offsets[i];
        return Fill(template, indexes.Select(i => i.ToString(CultureInfo.InvariantCulture)).ToArray());
    }

    /// <summary>
    /// The named choices of a selection, each filled in with its own stored arguments. Choices that
    /// would still read the same get their value added, so no two are indistinguishable.
    /// </summary>
    public static IReadOnlyList<DlsValueChoice> ForChoices(
        IReadOnlyList<DlsSelectionChoice> choices,
        IReadOnlyDictionary<int, IReadOnlyList<string>>? arguments)
    {
        var named = choices
            .Select(c => (c.Value, Label: Fill(c.Label,
                arguments is not null && c.Value is >= int.MinValue and <= int.MaxValue
                    ? arguments.GetValueOrDefault((int)c.Value) : null)))
            .ToList();
        var repeated = named.GroupBy(c => c.Label).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return named
            .Select(c => new DlsValueChoice(c.Value.ToString(CultureInfo.InvariantCulture),
                repeated.Contains(c.Label) ? $"{c.Label} ({c.Value})".TrimStart() : c.Label))
            .ToList();
    }

    /// <summary>Replace each <c>{n}</c>; one with no argument is dropped along with the separator it leaves.</summary>
    internal static string Fill(string template, IReadOnlyList<string>? arguments)
    {
        if (!template.Contains('{')) return template;
        bool dropped = false;
        var text = Placeholder().Replace(template, m =>
        {
            if (int.TryParse(m.Groups[1].Value, out int n) && arguments is not null && n < arguments.Count
                && !string.IsNullOrEmpty(arguments[n]))
                return arguments[n];
            dropped = true;
            return "";
        });
        return dropped ? Spaces().Replace(text, " ").Trim(' ', '-', ':', ',') : text;
    }

    [GeneratedRegex(@"\{(\d+)\}")]
    private static partial Regex Placeholder();

    [GeneratedRegex(@"\s{2,}")]
    private static partial Regex Spaces();
}
