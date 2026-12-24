using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CanAcq.App.Controls;
using CanAcq.App.Services;
using CanAcq.App.ViewModels;
using CanAcq.App.Views;

namespace CanAcq.App;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(66) };
    private AppSettings _settings = AppSettings.Load();
    private bool _closeConfirmed;

    public MainWindow() : this(null) { }

    public MainWindow(WorkspaceViewModel? workspace)
    {
        InitializeComponent();
        Workspace = workspace ?? new WorkspaceViewModel(new WindowDialogs(this));
        DataContext = Workspace;
        Plot.Model = Workspace.Plot;
        Analyze.Attach(Workspace);
        Plot.Changed += UpdateCursorText;
        TraceTable.SignalActivated += (message, signal) => Workspace.AddSignal(message.Name, signal.Name);
        Workspace.Refreshed += RefreshViews;
        Workspace.ContentChanged += OnContentChanged;
        Workspace.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(WorkspaceViewModel.MessageIsError)) UpdateMessageColor();
            if (e.PropertyName == nameof(WorkspaceViewModel.IsChronological))
            {
                if (Workspace.IsChronological) TraceTable.Following = true;
                else TraceTable.ScrollTo(0);
            }
            if (e.PropertyName == nameof(WorkspaceViewModel.ProjectPath) && Workspace.ProjectPath is { } path)
            {
                _settings = _settings.WithRecent(path);
                _settings.Save();
                UpdateRecentMenu();
            }
        };
        _timer.Tick += (_, _) => Workspace.Tick();
        ApplyTheme(_settings.Theme, save: false);
        UpdateRecentMenu();
        OnContentChanged();
        UpdateMessageColor();
    }

    public WorkspaceViewModel Workspace { get; }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);
        _timer.Start();
    }

    protected override async void OnClosing(WindowClosingEventArgs e)
    {
        base.OnClosing(e);
        if (_closeConfirmed) return;
        // The answer comes later, so cancel now and close again once it is known.
        e.Cancel = true;
        if (!await Workspace.ConfirmDiscardAsync()) return;
        _closeConfirmed = true;
        _timer.Stop();
        Workspace.Dispose();
        Close();
    }

    /// <summary>Shows simulated traffic with the sample database.</summary>
    public async Task StartDemoAsync(bool fullLoad)
    {
        OnAddSample(null, new RoutedEventArgs());
        Workspace.AddSignal("Vehicle_Status", "VehicleSpeed");
        Workspace.AddSignal("Motor_Status", "MotorTorque");
        Workspace.AddSignal("Pack_Status", "PackVoltage");
        Workspace.SelectedPort = Workspace.Ports.First(p => p.Name == (fullLoad ? "sim-full" : "sim"));
        await Workspace.StartAsync();
    }

    private void RefreshViews()
    {
        if (!TraceTable.IsEffectivelyVisible) return;
        TraceTable.RefreshRows();
        StatisticsTable.Show(Workspace.Statistics?.Messages ?? [], Workspace.Databases);
        Plot.Show([.. Workspace.Signals.Where(s => s.Plotted)]);
        LiveButton.IsEnabled = !Workspace.Plot.Following;
    }

    private void OnContentChanged()
    {
        RemoveDatabaseMenu.Items.Clear();
        foreach (var database in Workspace.LoadedDatabases.ToList())
        {
            var item = new MenuItem { Header = database.Name.Replace("_", "__") };
            item.Click += (_, _) => Workspace.RemoveDatabase(database);
            RemoveDatabaseMenu.Items.Add(item);
        }
        RemoveDatabaseMenu.IsEnabled = Workspace.LoadedDatabases.Count > 0;
        TraceTable.Following = true;
        UpdateCursorText();
    }

    private void OnTabChanged(object? sender, SelectionChangedEventArgs e)
    {
        // Selections inside the tabs also arrive here.
        if (ReferenceEquals(e.Source, Tabs)) Dispatcher.UIThread.Post(Analyze.RefreshAll);
    }

    // Trace

    private async void OnFindNext(object? sender, RoutedEventArgs e) => await FindNextAsync();

    private async void OnSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await FindNextAsync();
    }

    private async Task FindNextAsync()
    {
        if (await Workspace.FindNextAsync(TraceTable.SelectedRow) is not { } row) return;
        TraceTable.Following = false;
        TraceTable.Select(row, reveal: true);
    }

    // Transmit and signals

    private void OnSendOnce(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransmitRowViewModel row }) Workspace.SendOnce(row);
    }

    private void OnRemoveTransmit(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TransmitRowViewModel row }) Workspace.RemoveTransmitRow(row);
    }

    private void OnRemoveSignal(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: WatchedSignalViewModel signal }) Workspace.RemoveSignal(signal);
    }

    private void OnSwatchLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is Border { DataContext: WatchedSignalViewModel signal } border)
            border.Bind(BackgroundProperty, border.GetResourceObservable(signal.ColorKey));
    }

    // Graphics

    private void OnPlotLive(object? sender, RoutedEventArgs e) => ChangePlot(Workspace.Plot.Follow);
    private void OnPlotFit(object? sender, RoutedEventArgs e) => ChangePlot(Workspace.Plot.Fit);

    private void OnClearCursors(object? sender, RoutedEventArgs e) =>
        ChangePlot(() => (Workspace.Plot.Cursor1, Workspace.Plot.Cursor2) = (null, null));

    private void ChangePlot(Action change)
    {
        change();
        Plot.InvalidateVisual();
        UpdateCursorText();
    }

    private void UpdateCursorText()
    {
        CursorText.Text = PlotView.DescribeCursors(Workspace.Plot);
        CursorText.IsVisible = CursorText.Text.Length > 0;
        LiveButton.IsEnabled = !Workspace.Plot.Following;
    }

    // Menu

    private void OnExit(object? sender, RoutedEventArgs e) => Close();

    private void OnAddSample(object? sender, RoutedEventArgs e) =>
        Workspace.AddDatabase(Path.Combine(AppContext.BaseDirectory, "samples", "EV_sample.dbc"));

    private void OnLightTheme(object? sender, RoutedEventArgs e) => ApplyTheme("Light", save: true);
    private void OnDarkTheme(object? sender, RoutedEventArgs e) => ApplyTheme("Dark", save: true);

    private async void OnHelp(object? sender, RoutedEventArgs e) => await new WindowDialogs(this).AskAsync("Keys and mouse", """
        F5 starts, Shift+F5 stops the measurement.

        Trace: Enter or a click on the arrow shows the signals of a frame. Ctrl+C copies the selected line. Scrolling up stops following; End resumes it.

        Graphics: the wheel zooms, dragging moves, a click sets cursor 1, Shift+click sets cursor 2, a double click shows everything.
        """, "Close");

    private async void OnAbout(object? sender, RoutedEventArgs e) => await new WindowDialogs(this).AskAsync("About CANAcq Studio",
        $"CANAcq Studio {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}\n\nOpen-source interface for the Waveshare USB-CAN-A, released under the MIT License.\n\nNot affiliated with or endorsed by Waveshare.",
        "Close");

    private void ApplyTheme(string theme, bool save)
    {
        var dark = theme == "Dark";
        if (Application.Current is { } app) app.RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light;
        LightThemeItem.IsChecked = !dark;
        DarkThemeItem.IsChecked = dark;
        if (!save) return;
        _settings = _settings with { Theme = dark ? "Dark" : "Light" };
        _settings.Save();
    }

    private void UpdateMessageColor() => MessageBar.Bind(BackgroundProperty,
        MessageBar.GetResourceObservable(Workspace.MessageIsError ? "StudioTransmitRow" : "StudioSelection"));

    private void UpdateRecentMenu()
    {
        RecentMenu.Items.Clear();
        foreach (var path in _settings.RecentProjects)
        {
            var item = new MenuItem { Header = path.Replace("_", "__") };
            item.Click += (_, _) => Workspace.OpenProject(path);
            RecentMenu.Items.Add(item);
        }
        RecentMenu.IsEnabled = _settings.RecentProjects.Count > 0;
    }
}
