using System.Globalization;
using Avalonia.Controls;
using CanAcq.App.Controls;
using CanAcq.App.ViewModels;

namespace CanAcq.App.Views;

/// <summary>OBD-2 values, trouble codes, and readiness.</summary>
public partial class DiagnoseView : UserControl
{
    private WorkspaceViewModel? _workspace;

    public DiagnoseView()
    {
        InitializeComponent();
        CodeTable.Setup("Read the codes to see them here.",
            new RowColumn("Code", 80), new RowColumn("State", 100), new RowColumn("ECU", 100), new RowColumn("Description", 320));
        MonitorTable.Setup("The monitors show whether the emission checks have run since the codes were cleared.",
            new RowColumn("Monitor", 220), new RowColumn("State", 160));
        TransferTable.Setup("Requests to the vehicle and its answers appear here.",
            new RowColumn("Time (s)", 90, true), new RowColumn("Direction", 80), new RowColumn("ID", 90), new RowColumn("Content", 400));
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WorkspaceViewModel workspace || workspace == _workspace) return;
            _workspace = workspace;
            workspace.DiagnosticsChanged += Refresh;
            Refresh();
        };
    }

    private void Refresh()
    {
        if (_workspace is not { } workspace) return;
        CodeTable.Show([.. workspace.TroubleCodes.Select(c =>
            (new[] { c.Code, c.State.ToString(), c.Source.ToString("X", CultureInfo.InvariantCulture), c.Description }, false))]);
        MonitorTable.Show([.. (workspace.Readiness?.Monitors ?? []).Select(m => (new[] { m.Name, m.Complete ? "Complete" : "Not complete" }, !m.Complete))]);
        LampText.Text = workspace.Readiness == null ? "" : workspace.Readiness.LampOn ? "Malfunction lamp on" : "Malfunction lamp off";
        TransferTable.Show([.. workspace.Transfers]);
    }
}
