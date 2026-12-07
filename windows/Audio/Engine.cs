namespace SoundRouter.Audio;

/// Owns one DeviceRuntime per DeviceCfg.
public sealed class Engine : IDisposable
{
    readonly Dictionary<Guid, DeviceRuntime> _runtimes = new();

    public void Attach(DeviceCfg cfg)
    {
        if (_runtimes.ContainsKey(cfg.Id)) return;
        _runtimes[cfg.Id] = new DeviceRuntime(cfg);
    }

    public void Detach(DeviceCfg cfg)
    {
        if (!_runtimes.Remove(cfg.Id, out var rt)) return;
        rt.Dispose();
    }

    public void RestartAll() { foreach (var rt in _runtimes.Values) rt.Restart(); }
    public void Tick() { foreach (var rt in _runtimes.Values.ToArray()) rt.Tick(); }
    public void UpdateLevels() { foreach (var rt in _runtimes.Values) rt.UpdateLevels(); }

    public void Dispose()
    {
        foreach (var rt in _runtimes.Values) rt.Dispose();
        _runtimes.Clear();
    }
}
