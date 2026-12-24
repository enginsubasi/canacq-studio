using System.Diagnostics;
using System.Globalization;
using CanAcq.Core;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CanAcq.Core.Transmit;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>One editable line of the transmit list. Invalid input keeps the last valid frame and stops sending.</summary>
public sealed partial class TransmitRowViewModel : ObservableObject
{
    [ObservableProperty] private bool _active;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _idText = "";
    [ObservableProperty] private bool _extended;
    [ObservableProperty] private bool _remote;
    [ObservableProperty] private string _dataText = "";
    [ObservableProperty] private string _periodText = "";
    [ObservableProperty] private string _sentText = "0";
    [ObservableProperty] private string _error = "";

    public TransmitRowViewModel(TransmitEntry entry)
    {
        Item = new TransmitItem { Frame = CanFrame.Create(0, []) };
        _name = entry.Name;
        _idText = entry.Id;
        _extended = entry.Extended;
        _remote = entry.Remote;
        _dataText = entry.Data;
        _periodText = entry.PeriodMs > 0 ? entry.PeriodMs.ToString(CultureInfo.InvariantCulture) : "";
        _active = entry.Active;
        _waveforms = entry.Waveforms;
        Apply();
    }

    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private IReadOnlyDictionary<string, Waveform> _waveforms;
    private bool _updating;

    public TransmitItem Item { get; }

    /// <summary>The signals of the message if a database describes it.</summary>
    [ObservableProperty] private SignalContent? _content;

    [ObservableProperty] private IReadOnlyList<TransmitSignalViewModel> _signals = [];
    public string Title => Name.Length > 0 ? $"{IdText} {Name}" : IdText;
    public bool IsValid => Error.Length == 0;

    public static TransmitRowViewModel FromMessage(MessageDefinition message) => new(new TransmitEntry
    {
        Name = message.Name,
        Id = message.Id.ToString("X", CultureInfo.InvariantCulture),
        Extended = message.IsExtended,
        Data = string.Join(' ', Enumerable.Repeat("00", Math.Min(8, message.Length))),
        PeriodMs = message.CycleMs,
    });

    public TransmitEntry ToEntry() => new()
    {
        Name = Name, Id = IdText, Extended = Extended, Remote = Remote, Data = DataText,
        PeriodMs = TryParsePeriod(PeriodText, out var period) ? period : 0, Active = Active,
        Waveforms = Signals.Where(s => s.Waveform != null).ToDictionary(s => s.Signal.Name, s => s.Waveform!),
    };

    public void Refresh() => SentText = Item.Sent.ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>Looks up the message, so its signals can be edited.</summary>
    public void Bind(DatabaseSet databases)
    {
        var message = IsValid ? databases.Find(Item.Frame) : null;
        if (Content != null && ReferenceEquals(Content.Message, message)) return;
        if (Signals.Count > 0) _waveforms = ToEntry().Waveforms;
        Content = message == null ? null : new SignalContent(message) { Base = Item.Frame };
        Signals = Content == null ? [] : [.. message!.Signals.Where(s => s.IsValid).Select(s => new TransmitSignalViewModel(this, s, _waveforms.GetValueOrDefault(s.Name)))];
        UpdateContent();
    }

    /// <summary>Takes over a value set through a signal and shows the new data bytes.</summary>
    internal void SignalChanged()
    {
        if (Content == null) return;
        _updating = true;
        DataText = Controls.TraceView.FormatData(Content.Base);
        _updating = false;
        Item.Frame = Content.Base;
        UpdateContent();
    }

    private void UpdateContent() =>
        Item.Content = Content is { HasWaveforms: true } content ? _ => content.Build(_clock.Elapsed.TotalSeconds) : null;

    partial void OnActiveChanged(bool value) => Apply();
    partial void OnIdTextChanged(string value) => Apply();
    partial void OnExtendedChanged(bool value) => Apply();
    partial void OnRemoteChanged(bool value) => Apply();
    partial void OnDataTextChanged(string value) => Apply();
    partial void OnPeriodTextChanged(string value) => Apply();
    partial void OnNameChanged(string value)
    {
        Item.Name = value;
        OnPropertyChanged(nameof(Title));
    }

    private void Apply()
    {
        Error = Validate(out var frame, out var period);
        OnPropertyChanged(nameof(IsValid));
        Item.Name = Name;
        if (!IsValid)
        {
            Item.Active = false;
            return;
        }
        Item.Frame = frame;
        Item.PeriodMs = period;
        Item.Active = Active;
        OnPropertyChanged(nameof(Title));
        if (Content == null || _updating) return;
        Content.Base = frame;
        foreach (var signal in Signals) signal.Refresh();
    }

    private string Validate(out CanFrame frame, out double period)
    {
        frame = default;
        period = 0;
        if (!uint.TryParse(IdText.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id))
            return "Enter the ID as a hexadecimal number.";
        if (id > (Extended ? CanFrame.MaxExtendedId : CanFrame.MaxStandardId))
            return Extended ? "An extended ID is at most 1FFFFFFF." : "A standard ID is at most 7FF. Mark the message as extended for larger IDs.";
        if (!TryParseData(DataText, out var data)) return "Enter up to 8 bytes as pairs of hexadecimal digits.";
        if (!TryParsePeriod(PeriodText, out period)) return "Enter the cycle in milliseconds, at least 1, or leave it empty.";
        var flags = Extended ? FrameFlags.Extended : FrameFlags.None;
        frame = Remote ? CanFrame.CreateRemote(id, data.Length, flags) : CanFrame.Create(id, data, flags);
        return "";
    }

    private static bool TryParsePeriod(string text, out double period)
    {
        period = 0;
        if (string.IsNullOrWhiteSpace(text)) return true;
        return double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out period)
            && period is >= 1 and <= 3_600_000;
    }

    internal static bool TryParseData(string text, out byte[] data)
    {
        data = [];
        var digits = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (digits.Length % 2 != 0 || digits.Length > 16 || !digits.All(char.IsAsciiHexDigit)) return false;
        data = Convert.FromHexString(digits);
        return true;
    }
}

/// <summary>One signal of a message in the transmit list.</summary>
public sealed partial class TransmitSignalViewModel : ObservableObject
{
    private readonly TransmitRowViewModel _row;
    private bool _refreshing;

    [ObservableProperty] private string _valueText = "";
    [ObservableProperty] private string _rawText = "";
    [ObservableProperty] private Choice<WaveformKind> _kind;
    [ObservableProperty] private string _lowText;
    [ObservableProperty] private string _highText;
    [ObservableProperty] private string _periodText;
    [ObservableProperty] private bool _hasError;

    public TransmitSignalViewModel(TransmitRowViewModel row, SignalDefinition signal, Waveform? waveform)
    {
        _row = row;
        Signal = signal;
        var initial = waveform ?? new Waveform { Low = signal.Minimum, High = signal.Maximum > signal.Minimum ? signal.Maximum : signal.Minimum + 1 };
        _kind = Kinds.First(k => k.Value == initial.Kind);
        _lowText = Text(initial.Low);
        _highText = Text(initial.High);
        _periodText = Text(initial.PeriodSeconds);
        row.Content!.SetWaveform(signal, waveform);
        Refresh();
    }

    public static IReadOnlyList<Choice<WaveformKind>> AllKinds { get; } = [.. Enum.GetValues<WaveformKind>().Select(k => new Choice<WaveformKind>(k, k.ToString()))];
    public IReadOnlyList<Choice<WaveformKind>> Kinds => AllKinds;
    public SignalDefinition Signal { get; }
    public string Unit => Signal.Unit;
    public bool IsConstant => Kind.Value == WaveformKind.Constant;
    public bool HasRange => Kind.Value is not (WaveformKind.Constant or WaveformKind.Counter);
    public Waveform? Waveform => _row.Content?.GetWaveform(Signal);

    public string ToolTip => string.Join("\n", new[]
    {
        Signal.Comment, string.Create(CultureInfo.InvariantCulture, $"Range {Signal.Minimum} to {Signal.Maximum} {Signal.Unit}"),
        string.Join(", ", Signal.ValueNames.OrderBy(v => v.Key).Take(12).Select(v => $"{v.Key} = {v.Value}")),
    }.Where(t => t.Length > 0));

    public void Refresh()
    {
        if (_row.Content is not { } content) return;
        _refreshing = true;
        var raw = Signal.ExtractRaw(content.Base.Data);
        ValueText = Signal.NameOf(raw) ?? Signal.Format(Signal.ToPhysical(raw));
        RawText = "0x" + raw.ToString("X", CultureInfo.InvariantCulture);
        HasError = false;
        _refreshing = false;
    }

    /// <summary>Sets the constant value, as if it had been typed.</summary>
    public void Set(double physical)
    {
        _row.Content?.SetValue(Signal, physical);
        _row.SignalChanged();
        Refresh();
    }

    partial void OnValueTextChanged(string value)
    {
        if (_refreshing) return;
        var named = Signal.ValueNames.Where(v => v.Value.Equals(value.Trim(), StringComparison.OrdinalIgnoreCase)).Select(v => (double?)v.Key).FirstOrDefault();
        double? physical = named is { } key ? key * Signal.Factor + Signal.Offset : Number(value);
        HasError = physical == null;
        if (physical == null) return;
        _row.Content?.SetValue(Signal, physical.Value);
        _row.SignalChanged();
        RawText = "0x" + Signal.ExtractRaw(_row.Content!.Base.Data).ToString("X", CultureInfo.InvariantCulture);
    }

    partial void OnKindChanged(Choice<WaveformKind> value)
    {
        OnPropertyChanged(nameof(IsConstant));
        OnPropertyChanged(nameof(HasRange));
        ApplyWaveform();
    }

    partial void OnLowTextChanged(string value) => ApplyWaveform();
    partial void OnHighTextChanged(string value) => ApplyWaveform();
    partial void OnPeriodTextChanged(string value) => ApplyWaveform();

    private void ApplyWaveform()
    {
        var (low, high, period) = (Number(LowText), Number(HighText), Number(PeriodText));
        HasError = low == null || high == null || period is null or <= 0;
        if (HasError) return;
        _row.Content?.SetWaveform(Signal, new Waveform { Kind = Kind.Value, Low = low!.Value, High = high!.Value, PeriodSeconds = period!.Value });
        _row.SignalChanged();
    }

    private static string Text(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static double? Number(string text) =>
        double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && double.IsFinite(value) ? value : null;
}
