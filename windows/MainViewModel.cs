using System.Collections.ObjectModel;
using System.Windows.Threading;
using SoundRouter.Audio;

namespace SoundRouter;

public sealed class MainViewModel : Observable, IDisposable
{
    public static readonly Endpoint AutoOutput = new("", "Auto (VB-Cable \"CABLE Input\")", true);

    readonly Engine _engine = new();
    readonly string _path = ConfigFile.DefaultPath;
    readonly DispatcherTimer _levels, _tick, _save;
    string _lastSaved = "";
    DeviceCfg? _selected;
    bool _cableMissing;

    public ObservableCollection<DeviceCfg> Devices { get; } = new();
    /// Choices for "send mix to" (Auto first) and for monitors.
    public ObservableCollection<Endpoint> OutputDevices { get; } = new();
    /// Real outputs only (no "Auto"), for monitors.
    public ObservableCollection<Endpoint> PhysicalOutputs { get; } = new();

    public DeviceCfg? Selected { get => _selected; set => Set(ref _selected, value); }
    public bool CableMissing { get => _cableMissing; private set => Set(ref _cableMissing, value); }

    public MainViewModel()
    {
        RefreshDevices();
        foreach (var d in ConfigFile.Load(_path)) Devices.Add(d);
        if (Devices.Count == 0) Devices.Add(new DeviceCfg { Name = "SoundRouter" });
        foreach (var d in Devices) _engine.Attach(d);
        Selected = Devices[0];
        _lastSaved = ConfigFile.Serialize(Devices);

        _levels = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
        _levels.Tick += (_, _) => _engine.UpdateLevels();
        _levels.Start();

        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _tick.Tick += (_, _) => { _engine.Tick(); if (CableMissing) CableMissing = !Audio.Devices.CableInstalled; };
        _tick.Start();

        _save = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _save.Tick += (_, _) => Save();
        _save.Start();
    }

    /// Re-read the list of output devices (after plugging a headset or installing VB-Cable).
    public void RefreshDevices()
    {
        var outs = Audio.Devices.Outputs();
        Sync(PhysicalOutputs, outs);
        Sync(OutputDevices, outs.Prepend(AutoOutput).ToList());
        CableMissing = !outs.Any(o => o.IsCable);
    }

    /// Update in place (no Clear): a ComboBox whose list is emptied would reset the user's selection.
    static void Sync(ObservableCollection<Endpoint> list, IReadOnlyList<Endpoint> items)
    {
        for (int i = list.Count - 1; i >= 0; i--) if (!items.Contains(list[i])) list.RemoveAt(i);
        for (int i = 0; i < items.Count; i++)
        {
            if (i < list.Count && list[i] == items[i]) continue;
            int at = list.IndexOf(items[i]);
            if (at >= 0) list.Move(at, i); else list.Insert(i, items[i]);
        }
    }

    public void RestartAudio()
    {
        RefreshDevices();
        _engine.RestartAll();
    }

    public DeviceCfg AddDevice()
    {
        var names = Devices.Select(d => d.Name).ToHashSet();
        var d = new DeviceCfg { Name = ConfigFile.UniqueName("SoundRouter", names) };
        Devices.Add(d);
        _engine.Attach(d);
        Selected = d;
        return d;
    }

    public void RemoveDevice(DeviceCfg d)
    {
        int i = Devices.IndexOf(d);
        _engine.Detach(d);
        Devices.Remove(d);
        if (Devices.Count == 0) AddDevice();
        else if (Selected == d || Selected == null) Selected = Devices[Math.Min(i, Devices.Count - 1)];
    }

    public void AddSource(DeviceCfg d, SourceKind kind, string reference, string title)
    {
        if (kind == SourceKind.System && d.Sources.Any(s => s.Kind == SourceKind.System)) return;
        if (d.Sources.Any(s => s.Kind == kind && s.Ref == reference)) return;
        d.Sources.Add(new SourceCfg { Kind = kind, Ref = reference, Title = title });
    }

    public void AddMonitor(DeviceCfg d, Endpoint e) =>
        d.Monitors.Add(new MonitorCfg { DeviceId = e.Id });

    public void Save()
    {
        try
        {
            var json = ConfigFile.Serialize(Devices);
            if (json == _lastSaved) return;
            ConfigFile.Save(_path, Devices);
            _lastSaved = json;
        }
        catch { }
    }

    public void Dispose()
    {
        _levels.Stop(); _tick.Stop(); _save.Stop();
        Save();
        _engine.Dispose();
    }
}
