using System.Globalization;
using System.Numerics;
using System.Text;
using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// Writes an option's section numbers the way DLS and the installer manuals do: each number in its own
/// brackets, zero-padded, as in <c>[000][001][001]</c>.
/// </summary>
internal static class DlsSectionText
{
    /// <summary>
    /// The option's section address. After the brackets, <c>#n</c> is a module number, <c>&gt; n</c> a place
    /// within the section and <c>- n</c> the toggle (1-8) of an option that is a single bit; <c>[9] - n</c>
    /// is a toggle on the section's second page, and a leading <c>[*]</c> marks a virtual section.
    /// </summary>
    public static string Describe(OptionSectionMap option, string prefix = "")
    {
        if (option.Sections.Count == 0) return "";
        var lead = prefix.Length == 0 ? "" : $"[{prefix}]";
        return lead + string.Join(", ", option.Sections.Select(Describe));
    }

    private static string Describe(MappedSection section)
    {
        var sb = new StringBuilder();
        if (section.Virtual) sb.Append("[*]");
        for (int i = 0; i < section.SectionNumbers.Count; i++)
        {
            int digits = i < section.SubSectionLengths.Count ? section.SubSectionLengths[i] : 3;
            sb.Append('[').Append(section.SectionNumbers[i].ToString("D" + digits, CultureInfo.InvariantCulture)).Append(']');
        }
        if (section.ModuleNumber != 0) sb.Append('#').Append(section.ModuleNumber);
        if (section.Index != 0) sb.Append(" > ").Append(section.Index);

        if (section.Mask is { } mask && mask.Sum(b => BitOperations.PopCount(b)) == 1)
        {
            int at = 0;
            while (mask[at] == 0) at++;
            sb.Append(at == 0 ? " - " : "[9] - ").Append(BitOperations.TrailingZeroCount(mask[at]) + 1);
        }
        return sb.ToString();
    }
}
