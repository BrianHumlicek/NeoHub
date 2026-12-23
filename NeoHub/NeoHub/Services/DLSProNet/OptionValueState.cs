using DSC.TLink.DLSProNet;

namespace NeoHub.Services.DLSProNet;

/// <summary>
/// The one editable value of an option on the Installer Console: what the panel last reported and what
/// the user has changed it to since.
/// </summary>
public class OptionValueState
{
    private DlsOptionValueCodec _codec;

    public OptionValueState(DlsOptionValueCodec codec) => _codec = codec;

    /// <summary>Replaced when choice names become known, which must happen before the value is read.</summary>
    public DlsOptionValueCodec Codec
    {
        get => _codec;
        set => _codec = value;
    }

    /// <summary>Set when the option tree marks the option read-only.</summary>
    public bool MarkedReadOnly { get; set; }
    public bool ReadOnly => MarkedReadOnly || !Codec.CanWrite;

    public bool Busy { get; set; }

    /// <summary>Whether the panel has reported a value, so that there is something to show and change.</summary>
    public bool IsRead { get; private set; }

    /// <summary>The panel answered a read of this option with a refusal.</summary>
    public bool Unavailable { get; set; }

    /// <summary>The value on the panel; null when it holds something this option's type does not cover.</summary>
    public string? PanelValue { get; private set; }

    /// <summary>The value in the control.</summary>
    public string? Value { get; private set; }

    /// <summary>Why the value in the control cannot be written, once that has been tried.</summary>
    public string? Problem { get; private set; }

    public bool Changed => IsRead && (Value ?? "") != (PanelValue ?? "");

    /// <summary>Take the panel's bytes, replacing whatever was in the control.</summary>
    public void SetFromPanel(byte[] sectionBytes)
    {
        PanelValue = Codec.Decode(sectionBytes);
        IsRead = true;
        Unavailable = false;
        Undo();
    }

    public void Edit(string? value)
    {
        Value = value is null ? null : Codec.Normalize(value);
        Problem = null;
    }

    public void Undo() => Edit(PanelValue);

    /// <summary>The bytes to write for the value in the control, or null with <see cref="Problem"/> set.</summary>
    public byte[]? Encode()
    {
        var bytes = Codec.Encode(Value ?? "", out var problem);
        Problem = problem;
        return bytes;
    }

    /// <summary>A value as the user reads it.</summary>
    public string Describe(string? value) => Codec.Kind switch
    {
        _ when value is null => "an unrecognised value",
        DlsValueKind.Toggle => value == "true" ? "On" : "Off",
        DlsValueKind.Choice => Codec.Choices.FirstOrDefault(c => c.Value == value)?.Label ?? $"Unknown ({value})",
        DlsValueKind.Date or DlsValueKind.Time or DlsValueKind.DateTime when value.Length == 0 => "(not set)",
        DlsValueKind.DateTime => value.Replace('T', ' '),
        _ => value.Length == 0 ? "(empty)" : value,
    };
}
