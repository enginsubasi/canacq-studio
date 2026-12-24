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
        Apply();
    }

    public TransmitItem Item { get; }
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
    };

    public void Refresh() => SentText = Item.Sent.ToString("N0", CultureInfo.InvariantCulture);

    partial void OnActiveChanged(bool value) => Apply();
    partial void OnIdTextChanged(string value) => Apply();
    partial void OnExtendedChanged(bool value) => Apply();
    partial void OnRemoteChanged(bool value) => Apply();
    partial void OnDataTextChanged(string value) => Apply();
    partial void OnPeriodTextChanged(string value) => Apply();
    partial void OnNameChanged(string value) => Item.Name = value;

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

    private static bool TryParseData(string text, out byte[] data)
    {
        data = [];
        var digits = string.Concat(text.Where(c => !char.IsWhiteSpace(c)));
        if (digits.Length % 2 != 0 || digits.Length > 16 || !digits.All(char.IsAsciiHexDigit)) return false;
        data = Convert.FromHexString(digits);
        return true;
    }
}
