using Avalonia.Controls;
using Avalonia.Interactivity;
using CanAcq.Core.Analysis;
using CanAcq.Core.Databases;
using CanAcq.Core.Projects;

namespace CanAcq.App.Views;

public partial class FormulaWindow : Window
{
    private readonly DatabaseSet _databases = DatabaseSet.Empty;

    public FormulaWindow() => InitializeComponent();

    public FormulaWindow(DatabaseSet databases) : this()
    {
        _databases = databases;
        Help.Text = "Use signal names, or Message.Signal if a name is not unique. Operators: + - * / % ^ and comparisons. Functions: "
            + string.Join(", ", Expression.FunctionNames) + ".";
        FormulaBox.TextChanged += (_, _) => Check();
        NameBox.TextChanged += (_, _) => Check();
        Check();
    }

    private void Check()
    {
        var problem = "";
        if (!string.IsNullOrWhiteSpace(FormulaBox.Text))
        {
            try
            {
                if (Expression.Parse(FormulaBox.Text, _databases).Inputs.Count == 0) problem = "The formula must use at least one signal.";
            }
            catch (ExpressionException e) { problem = e.Message; }
        }
        Problem.Text = problem;
        Accept.IsEnabled = problem.Length == 0 && !string.IsNullOrWhiteSpace(FormulaBox.Text) && !string.IsNullOrWhiteSpace(NameBox.Text);
    }

    private void OnAccept(object? sender, RoutedEventArgs e) => Close(new WatchedSignal
    {
        Signal = NameBox.Text!.Trim(), Formula = FormulaBox.Text!.Trim(), Unit = UnitBox.Text?.Trim() ?? "",
    });

    private void OnCancel(object? sender, RoutedEventArgs e) => Close(null);
}
