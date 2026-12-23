using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>One named choice of a selection option: the value the panel stores and its display text.</summary>
public sealed record DlsSelectionChoice(long Value, string Label);

/// <summary>
/// Supplies the human-readable DLS display text for a selection option's choices, keyed by
/// <see cref="OptionId"/> and scoped to a device. This is the copyrighted DLS install data surfaced
/// through the Installer Console seam — a source reads it from the user's own install at runtime (see
/// the DLS library) and NeoHub ships none of it, so the default source is the empty
/// <see cref="NullDlsLabelSource"/>. Choice names only enrich the structural naming NeoHub already
/// provides (<see cref="IDlsOptionNaming"/>); they are never required for the page to work.
/// </summary>
/// <remarks>
/// Choice sets are per-device in DLS (the same selection type resolves to different names on different
/// panels), so the lookup takes the resolved <see cref="DlsArchiveEntry"/> for the connected device.
/// There is no per-option display label in the store (the option's name stays the bundled structural
/// name); only selection choices and the device's own name carry phrases.
/// </remarks>
public interface IDlsLabelSource
{
    /// <summary>True when a label store is configured and readable; false for the null source.</summary>
    bool IsAvailable { get; }

    /// <summary>
    /// The named choices of a selection option on the device the entry describes, ordered by stored
    /// value, or null when the option is not a selection, the device cannot be resolved in the store,
    /// or the store is the null source. The caller maps a decoded value to its name; values 255
    /// (1-byte) / 65535 (2-byte) are the free-form sentinel, not named choices.
    /// </summary>
    Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
        DlsArchiveEntry device, OptionId id, CancellationToken ct = default);

    /// <summary>The device's own display name from the store, or null when unavailable.</summary>
    Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default);

    /// <summary>
    /// Resolve DLS base-phrase ids to display text — the option-tree node names
    /// (<see cref="DlsViewOptionNode.ShortPhraseId"/> / <see cref="DlsViewOptionNode.LongPhraseId"/>).
    /// Returns a map of id → text for the ids that resolve; ids that do not (and id 0, "no phrase") are
    /// simply absent. Empty from the null source. Phrases are global to the install (translated per the
    /// configured language), so the <paramref name="device"/> is used only to scope an imported store.
    /// </summary>
    Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
        DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default);
}

/// <summary>The default label source: no DLS install data. Everything returns "none".</summary>
public sealed class NullDlsLabelSource : IDlsLabelSource
{
    public static readonly NullDlsLabelSource Instance = new();

    public bool IsAvailable => false;

    public Task<IReadOnlyList<DlsSelectionChoice>?> GetSelectionChoicesAsync(
        DlsArchiveEntry device, OptionId id, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<DlsSelectionChoice>?>(null);

    public Task<string?> GetDeviceLabelAsync(DlsArchiveEntry device, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);

    public Task<IReadOnlyDictionary<uint, string>> GetPhrasesAsync(
        DlsArchiveEntry device, IReadOnlyCollection<uint> phraseIds, CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyDictionary<uint, string>>(new Dictionary<uint, string>());
}
