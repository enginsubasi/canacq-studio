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
        FreezeTable.Setup("Read the codes. If a fault turned on the malfunction lamp, the conditions at that moment appear here.",
            new RowColumn("Code", 80), new RowColumn("ECU", 80), new RowColumn("Value", 260), new RowColumn("Reading", 120, true), new RowColumn("Unit", 80));
        TestTable.Setup("Results of the ECU's own tests with their limits, for example misfires per cylinder.",
            new RowColumn("Monitor", 250), new RowColumn("Test", 220), new RowColumn("Result", 90, true), new RowColumn("Low", 90, true), new RowColumn("High", 90, true), new RowColumn("", 80));
        UnitTable.Setup("Find the units, then choose one to see its codes.",
            new RowColumn("Code", 90), new RowColumn("Hex", 70), new RowColumn("State", 165), new RowColumn("Description", 100));
        DataContextChanged += (_, _) =>
        {
            if (DataContext is not WorkspaceViewModel workspace || workspace == _workspace) return;
            _workspace = workspace;
            workspace.DiagnosticsChanged += Refresh;
            LivePlot.Model = workspace.LivePlot;
            workspace.Refreshed += () =>
            {
                if (LivePlot.IsEffectivelyVisible) LivePlot.Show([.. workspace.Pids.Where(p => p.IsSelected)]);
            };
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
        FreezeTable.Show([.. workspace.FreezeFrames.SelectMany(f => f.Values.Select(v =>
            (new[] { f.Code, f.Source.ToString("X", CultureInfo.InvariantCulture), v.Pid.Name, v.Pid.Format(v.Value), v.Pid.Unit }, false)))]);
        TestTable.Show([.. workspace.MonitorTests.Select(t =>
            (new[] { t.MonitorName, t.TestName, t.Format(t.Value), t.Format(t.Low), t.Format(t.High), t.Passed ? "passed" : "failed" }, !t.Passed))]);
        UnitTable.Show([.. (workspace.SelectedUnit?.Codes ?? []).Select(c => (new[] { c.Code, c.Hex, c.State, c.Description }, c.IsActive))]);
        TransferTable.Show([.. workspace.Transfers]);
    }
}
