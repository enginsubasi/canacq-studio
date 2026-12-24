using System.Globalization;
using CanAcq.Core;
using CanAcq.Core.Analysis;
using CanAcq.Core.Automation;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>One editable auto reply.</summary>
public sealed partial class ReplyRowViewModel(ReplyEntry entry) : ObservableObject
{
    [ObservableProperty] private bool _active = entry.Active;
    [ObservableProperty] private string _whenText = entry.When;
    [ObservableProperty] private string _idText = entry.Id;
    [ObservableProperty] private bool _extended = entry.Extended;
    [ObservableProperty] private string _dataText = entry.Data;
    [ObservableProperty] private string _delayText = entry.DelayMs.ToString("0.###", CultureInfo.InvariantCulture);
    [ObservableProperty] private string _sentText = "0";
    [ObservableProperty] private string _error = "";

    private long _sentBefore;

    public ReplyRule? Rule { get; private set; }

    /// <summary>Raised after an edit, so running replies can be replaced.</summary>
    public event Action? Changed;

    public ReplyEntry ToEntry() => new()
    {
        Active = Active, When = WhenText, Id = IdText, Extended = Extended, Data = DataText, DelayMs = ParseDelay() ?? 0,
    };

    /// <summary>Creates the rule for the current input, or explains why there is none.</summary>
    public void Build(DatabaseSet databases)
    {
        _sentBefore += Rule?.Sent ?? 0;
        Rule = null;
        Error = "";
        if (!FrameFilter.TryParse(WhenText, databases, out var filter, out var problem)) Error = problem;
        else if (!uint.TryParse(IdText.Trim(), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var id)
            || id > (Extended ? CanFrame.MaxExtendedId : CanFrame.MaxStandardId)) Error = "The reply ID is not valid.";
        else if (!TransmitRowViewModel.TryParseData(DataText, out var data)) Error = "Enter up to 8 bytes as pairs of hexadecimal digits.";
        else if (ParseDelay() is not { } delay) Error = "The delay must be a number of milliseconds.";
        else
        {
            try { Rule = new ReplyRule(filter, CanFrame.Create(id, data, Extended ? FrameFlags.Extended : FrameFlags.None), delay); }
            catch (ArgumentException e) { Error = e.Message; }
        }
    }

    public void Refresh() => SentText = (_sentBefore + (Rule?.Sent ?? 0)).ToString("N0", CultureInfo.InvariantCulture);

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(Active) or nameof(WhenText) or nameof(IdText) or nameof(Extended) or nameof(DataText) or nameof(DelayText)) Changed?.Invoke();
    }

    private double? ParseDelay() =>
        double.TryParse(DelayText.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value <= 60_000 ? value : null;
}
