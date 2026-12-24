using System.Globalization;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Recording;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CanAcq.App.ViewModels;

/// <summary>One editable trigger.</summary>
public sealed partial class TriggerRowViewModel : ObservableObject
{
    private readonly DatabaseSet _databases;

    [ObservableProperty] private Choice<TriggerKind> _kind;
    [ObservableProperty] private string _text;
    [ObservableProperty] private string _limitText;
    [ObservableProperty] private string _beforeText;
    [ObservableProperty] private string _afterText;
    [ObservableProperty] private string _problem = "";

    public TriggerRowViewModel(TriggerDefinition definition, DatabaseSet databases)
    {
        _databases = databases;
        _kind = Kinds.First(k => k.Value == definition.Kind);
        _text = definition.Text;
        _limitText = Number(definition.LimitMs);
        _beforeText = Number(definition.BeforeMs);
        _afterText = Number(definition.AfterMs);
        Check();
    }

    public IReadOnlyList<Choice<TriggerKind>> Kinds { get; } =
    [
        new(TriggerKind.Condition, "Condition becomes true"), new(TriggerKind.Frame, "Frame arrives"), new(TriggerKind.MissingMessage, "Message is missing"),
    ];

    public bool HasLimit => Kind.Value == TriggerKind.MissingMessage;
    public string Hint => Kind.Value == TriggerKind.Condition ? "MotorTorque > 200 && VehicleSpeed < 10" : "7A0 or a message name";
    public bool IsValid => Problem.Length == 0;

    public TriggerDefinition ToDefinition() => new()
    {
        Kind = Kind.Value, Text = Text.Trim(), LimitMs = Parse(LimitText) ?? 0, BeforeMs = Parse(BeforeText) ?? 0, AfterMs = Parse(AfterText) ?? 0,
    };

    partial void OnKindChanged(Choice<TriggerKind> value)
    {
        OnPropertyChanged(nameof(HasLimit));
        OnPropertyChanged(nameof(Hint));
        Check();
    }

    partial void OnTextChanged(string value) => Check();
    partial void OnLimitTextChanged(string value) => Check();
    partial void OnBeforeTextChanged(string value) => Check();
    partial void OnAfterTextChanged(string value) => Check();

    private void Check()
    {
        if (Parse(BeforeText) == null || Parse(AfterText) == null || Parse(LimitText) == null) Problem = "Times are numbers in milliseconds.";
        else
        {
            try
            {
                _ = new TriggerEvaluator(ToDefinition(), _databases);
                Problem = "";
            }
            catch (ExpressionException e) { Problem = e.Message; }
        }
        OnPropertyChanged(nameof(IsValid));
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static double? Parse(string? text) =>
        double.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value) && value <= 86_400_000 ? value : null;
}
