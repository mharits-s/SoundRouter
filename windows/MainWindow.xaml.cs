using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using SoundRouter.Audio;

namespace SoundRouter;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        PresetBox.ItemsSource = DeviceCfg.EqPresets.Select(p => new { p.Name, p.Db }).ToList();
        _vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.Selected)) UpdateVisibility();
            if (e.PropertyName == nameof(MainViewModel.CableMissing)) UpdateVisibility();
        };
        UpdateVisibility();
    }

    void UpdateVisibility()
    {
        Detail.Visibility = _vm.Selected == null ? Visibility.Collapsed : Visibility.Visible;
        CableBanner.Visibility = _vm.CableMissing ? Visibility.Visible : Visibility.Collapsed;
    }

    void Window_Closing(object? sender, CancelEventArgs e) => _vm.Dispose();

    // ---- devices ----
    void NewDevice_Click(object sender, RoutedEventArgs e) => _vm.AddDevice();

    void DeleteDevice_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } d) return;
        var ok = MessageBox.Show(this, $"Delete \"{d.Name}\" and its sources?", "SoundRouter",
            MessageBoxButton.OKCancel, MessageBoxImage.Question);
        if (ok == MessageBoxResult.OK) _vm.RemoveDevice(d);
    }

    void Restart_Click(object sender, RoutedEventArgs e) => _vm.RestartAudio();
    void Recheck_Click(object sender, RoutedEventArgs e) => _vm.RestartAudio();

    void Download_Click(object sender, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://vb-audio.com/Cable/") { UseShellExecute = true });

    // ---- sources ----
    void AddSource_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } d) return;
        var menu = new ContextMenu();

        var system = new MenuItem { Header = "System audio (everything you hear)" };
        system.Click += (_, _) => _vm.AddSource(d, SourceKind.System, "", "System audio");
        menu.Items.Add(system);

        var apps = new MenuItem { Header = "App" };
        var list = Devices.RunningApps();
        if (list.Count == 0) apps.Items.Add(new MenuItem { Header = "(no apps found)", IsEnabled = false });
        foreach (var a in list)
        {
            var title = a.Title.Length > 0 ? $"{a.ProcessName}  –  {Trim(a.Title, 40)}" : a.ProcessName;
            var item = new MenuItem { Header = (a.HasAudio ? "♪ " : "    ") + title };
            var app = a;
            item.Click += (_, _) => _vm.AddSource(d, SourceKind.App, app.ProcessName, app.ProcessName);
            apps.Items.Add(item);
        }
        menu.Items.Add(apps);

        var mics = new MenuItem { Header = "Microphone" };
        var inputs = Devices.Inputs();
        if (inputs.Count == 0) mics.Items.Add(new MenuItem { Header = "(no microphones found)", IsEnabled = false });
        foreach (var m in inputs)
        {
            var item = new MenuItem { Header = m.Name };
            var mic = m;
            item.Click += (_, _) => _vm.AddSource(d, SourceKind.Mic, mic.Id, mic.Name);
            mics.Items.Add(item);
        }
        menu.Items.Add(mics);

        Show(menu, (Button)sender);
    }

    void RemoveSource_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } d && ((FrameworkElement)sender).DataContext is SourceCfg s) d.Sources.Remove(s);
    }

    // ---- monitors ----
    void AddMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is not { } d) return;
        _vm.RefreshDevices();
        var menu = new ContextMenu();
        foreach (var o in _vm.PhysicalOutputs.Where(o => !o.IsCable))
        {
            var item = new MenuItem { Header = o.Name };
            var ep = o;
            item.Click += (_, _) => _vm.AddMonitor(d, ep);
            menu.Items.Add(item);
        }
        if (menu.Items.Count == 0) menu.Items.Add(new MenuItem { Header = "(no output devices found)", IsEnabled = false });
        Show(menu, (Button)sender);
    }

    void RemoveMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (_vm.Selected is { } d && ((FrameworkElement)sender).DataContext is MonitorCfg m) d.Monitors.Remove(m);
    }

    // ---- EQ ----
    void Preset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_vm.Selected is not { } d || PresetBox.SelectedIndex < 0) return;
        d.SetEq(DeviceCfg.EqPresets[PresetBox.SelectedIndex].Db);
        PresetBox.SelectedIndex = -1;   // a preset is an action, not a state
    }

    static void Show(ContextMenu menu, Button anchor)
    {
        menu.PlacementTarget = anchor;
        menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    static string Trim(string s, int n) => s.Length <= n ? s : s[..(n - 1)] + "…";
}
