using System.Collections.Specialized;
using System.ComponentModel;
using NAudio.CoreAudioApi;
using NAudio.Dsp;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace SoundRouter.Audio;

/// Live audio of one DeviceCfg: sources -> mixer (gain, master volume, EQ) -> WASAPI output, plus monitors.
/// All methods run on the UI thread; the audio threads only read `Cfg` values and swap-in arrays.
public sealed class DeviceRuntime : IDisposable
{
    public DeviceCfg Cfg { get; }
    Mixer? _mixer;
    WasapiOut? _out;
    MMDevice? _outDevice;
    int _rate;

    public bool Running => _out != null;
    public float Peak => _mixer?.TakePeak() ?? 0;

    public DeviceRuntime(DeviceCfg cfg)
    {
        Cfg = cfg;
        cfg.PropertyChanged += OnCfgChanged;
        cfg.Sources.CollectionChanged += OnSources;
        cfg.Monitors.CollectionChanged += OnMonitors;
        Start();
    }

    void OnCfgChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(DeviceCfg.Enabled) or nameof(DeviceCfg.OutputId)) Restart();
    }

    public void Restart() { Stop(); Start(); }

    public void Start()
    {
        if (Running) return;
        if (!Cfg.Enabled) { Cfg.Status = "Off"; return; }
        try
        {
            _outDevice = Devices.ResolveOutput(Cfg.OutputId);
            if (_outDevice == null)
            {
                Cfg.Status = string.IsNullOrEmpty(Cfg.OutputId)
                    ? "VB-Cable not found. Install it, then restart audio."
                    : "Output device not available.";
                return;
            }
            _rate = _outDevice.AudioClient.MixFormat.SampleRate;
            _mixer = new Mixer(Cfg, _rate);
            _out = new WasapiOut(_outDevice, AudioClientShareMode.Shared, true, 40);
            _out.Init(new SampleToWaveProvider(_mixer));
            foreach (var s in Cfg.Sources) _mixer.Add(new SourceRuntime(s, _rate, _outDevice.ID));
            foreach (var m in Cfg.Monitors) _mixer.Add(new MonitorRuntime(m, _rate, _outDevice.ID));
            _out.Play();
            Cfg.Status = "Running";
        }
        catch (Exception e)
        {
            Cfg.Status = "Could not start: " + e.Message;
            Stop(keepStatus: true);
        }
    }

    public void Stop(bool keepStatus = false)
    {
        try { _out?.Stop(); } catch { }
        try { _out?.Dispose(); } catch { }
        _out = null;
        _mixer?.Dispose();
        _mixer = null;
        try { _outDevice?.Dispose(); } catch { }
        _outDevice = null;
        foreach (var s in Cfg.Sources) { s.Status = ""; s.Level = 0; }
        foreach (var m in Cfg.Monitors) m.Status = "";
        Cfg.Level = 0;
        if (!keepStatus) Cfg.Status = Cfg.Enabled ? "Stopped" : "Off";
    }

    void OnSources(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (_mixer == null || _outDevice == null) return;
        if (e.OldItems != null) foreach (SourceCfg c in e.OldItems) _mixer.RemoveSource(c);
        if (e.NewItems != null) foreach (SourceCfg c in e.NewItems) _mixer.Add(new SourceRuntime(c, _rate, _outDevice.ID));
    }

    void OnMonitors(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (_mixer == null || _outDevice == null) return;
        if (e.OldItems != null) foreach (MonitorCfg c in e.OldItems) _mixer.RemoveMonitor(c);
        if (e.NewItems != null) foreach (MonitorCfg c in e.NewItems) _mixer.Add(new MonitorRuntime(c, _rate, _outDevice.ID));
    }

    /// Every ~2 s: retry what failed (app not running yet, device replugged, VB-Cable installed meanwhile).
    public void Tick()
    {
        if (!Running)
        {
            if (Cfg.Enabled) Start();
            return;
        }
        _mixer?.Tick();
    }

    public void UpdateLevels()
    {
        float p = Peak;
        Cfg.Level = Smooth(Cfg.Level, p);
        _mixer?.UpdateSourceLevels();
    }

    internal static float Smooth(float old, float peak)
    {
        float v = MathF.Sqrt(Math.Clamp(peak, 0, 1));   // roughly perceptual
        return v > old ? v : old * 0.85f + v * 0.15f;
    }

    public void Dispose()
    {
        Cfg.PropertyChanged -= OnCfgChanged;
        Cfg.Sources.CollectionChanged -= OnSources;
        Cfg.Monitors.CollectionChanged -= OnMonitors;
        Stop(keepStatus: true);
    }
}

/// The audio-thread side: pulled by the output, mixes the sources and feeds the monitors.
sealed class Mixer : ISampleProvider, IDisposable
{
    readonly DeviceCfg _cfg;
    volatile SourceRuntime[] _sources = Array.Empty<SourceRuntime>();
    volatile MonitorRuntime[] _monitors = Array.Empty<MonitorRuntime>();
    readonly object _lock = new();
    float[] _tmp = new float[0];
    float _peak;

    // EQ: peaking biquads in series, one chain per channel
    readonly BiQuadFilter?[,] _eq = new BiQuadFilter?[2, DeviceCfg.EqBands];
    readonly float[] _eqApplied = new float[DeviceCfg.EqBands];
    readonly bool[] _eqActive = new bool[DeviceCfg.EqBands];
    bool _eqInit;

    public WaveFormat WaveFormat { get; }

    public Mixer(DeviceCfg cfg, int rate)
    {
        _cfg = cfg;
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(rate, 2);
    }

    public float TakePeak() { float p = _peak; _peak = 0; return p; }

    public void Add(SourceRuntime s) { lock (_lock) _sources = _sources.Append(s).ToArray(); s.TryStart(); }
    public void Add(MonitorRuntime m) { lock (_lock) _monitors = _monitors.Append(m).ToArray(); m.TryStart(); }

    public void RemoveSource(SourceCfg c)
    {
        SourceRuntime? gone;
        lock (_lock)
        {
            gone = _sources.FirstOrDefault(s => s.Cfg == c);
            _sources = _sources.Where(s => s != gone).ToArray();
        }
        gone?.Dispose();
    }

    public void RemoveMonitor(MonitorCfg c)
    {
        MonitorRuntime? gone;
        lock (_lock)
        {
            gone = _monitors.FirstOrDefault(m => m.Cfg == c);
            _monitors = _monitors.Where(m => m != gone).ToArray();
        }
        gone?.Dispose();
    }

    public void Tick()
    {
        foreach (var s in _sources) s.Tick();
        foreach (var m in _monitors) m.Tick();
    }

    public void UpdateSourceLevels() { foreach (var s in _sources) s.UpdateLevel(); }

    public int Read(float[] buffer, int offset, int count)
    {
        Array.Clear(buffer, offset, count);
        if (_tmp.Length < count) _tmp = new float[count];

        foreach (var s in _sources) s.MixInto(buffer, offset, _tmp, count);

        float vol = _cfg.Volume;
        for (int i = 0; i < count; i++) buffer[offset + i] *= vol;

        if (_cfg.EqOn) ApplyEq(buffer, offset, count);

        float peak = 0;
        for (int i = 0; i < count; i++)
        {
            float v = buffer[offset + i];
            if (v > 1f) v = 1f; else if (v < -1f) v = -1f;
            buffer[offset + i] = v;
            float a = Math.Abs(v);
            if (a > peak) peak = a;
        }
        if (peak > _peak) _peak = peak;

        foreach (var m in _monitors) m.Feed(buffer, offset, count);
        return count;
    }

    void ApplyEq(float[] buf, int off, int count)
    {
        var eq = _cfg.Eq;
        bool any = false;
        for (int b = 0; b < DeviceCfg.EqBands; b++)
        {
            float g = b < eq.Count ? eq[b] : 0;
            if (!_eqInit || g != _eqApplied[b])
            {
                _eqApplied[b] = g;
                _eqActive[b] = g != 0;
                if (g != 0)
                {
                    for (int c = 0; c < 2; c++)
                    {
                        if (_eq[c, b] == null) _eq[c, b] = BiQuadFilter.PeakingEQ(WaveFormat.SampleRate, DeviceCfg.EqFreqs[b], 1f, g);
                        else _eq[c, b]!.SetPeakingEq(WaveFormat.SampleRate, DeviceCfg.EqFreqs[b], 1f, g);
                    }
                }
            }
            any |= _eqActive[b];
        }
        _eqInit = true;
        if (!any) return;

        for (int i = 0; i < count; i += 2)
        {
            float l = buf[off + i], r = buf[off + i + 1];
            for (int b = 0; b < DeviceCfg.EqBands; b++)
            {
                if (!_eqActive[b]) continue;
                l = _eq[0, b]!.Transform(l);
                r = _eq[1, b]!.Transform(r);
            }
            buf[off + i] = l; buf[off + i + 1] = r;
        }
    }

    public void Dispose()
    {
        SourceRuntime[] s; MonitorRuntime[] m;
        lock (_lock) { s = _sources; m = _monitors; _sources = Array.Empty<SourceRuntime>(); _monitors = Array.Empty<MonitorRuntime>(); }
        foreach (var x in s) x.Dispose();
        foreach (var x in m) x.Dispose();
    }
}

/// One source: capture -> stereo float -> resampled to the mix rate.
sealed class SourceRuntime : IDisposable
{
    public SourceCfg Cfg { get; }
    readonly int _rate;
    readonly string _outputId;
    ICapture? _cap;
    ISampleProvider? _chain;
    float _peak;

    public SourceRuntime(SourceCfg cfg, int rate, string outputId) { Cfg = cfg; _rate = rate; _outputId = outputId; }

    public void TryStart()
    {
        if (_cap != null) return;
        ICapture? cap = null;
        try
        {
            cap = Create();
            if (cap == null) return;   // Status already explains why
            cap.Start();
            ISampleProvider sp = new FrameReader(cap.Buffer, cap.Format);
            if (sp.WaveFormat.SampleRate != _rate) sp = new WdlResamplingSampleProvider(sp, _rate);
            _chain = sp;
            _cap = cap;
            Cfg.Status = "";
        }
        catch (Exception e)
        {
            cap?.Dispose();
            _cap = null; _chain = null;
            Cfg.Status = e.Message;
        }
    }

    ICapture? Create()
    {
        switch (Cfg.Kind)
        {
            case SourceKind.System:
            {
                var dev = Devices.DefaultRender();
                if (dev == null) { Cfg.Status = "No default output device."; return null; }
                if (dev.ID == _outputId)
                {
                    dev.Dispose();
                    Cfg.Status = "Windows default output is the router's own output (feedback). Set your speakers as default.";
                    return null;
                }
                return WasapiSource.Loopback(dev);
            }
            case SourceKind.Mic:
            {
                var dev = Devices.Get(Cfg.Ref);
                if (dev == null) { Cfg.Status = "Microphone not available."; return null; }
                return WasapiSource.Mic(dev);
            }
            default:
            {
                var pid = Devices.FindPid(Cfg.Ref);
                if (pid == null) { Cfg.Status = $"{Cfg.Ref} is not running."; return null; }
                return new ProcessLoopbackCapture(pid.Value);
            }
        }
    }

    public void Tick()
    {
        if (_cap?.Error != null)
        {
            Cfg.Status = _cap.Error;
            _cap.Dispose(); _cap = null; _chain = null;
        }
        if (_cap == null) TryStart();
    }

    public void MixInto(float[] dst, int off, float[] tmp, int count)
    {
        var chain = _chain;
        if (chain == null) return;
        int n = chain.Read(tmp, 0, count);   // always read, even when muted, so the capture buffer keeps draining
        float g = Cfg.Muted ? 0 : Cfg.Gain, peak = 0;
        for (int i = 0; i < n; i++)
        {
            float v = tmp[i];
            float a = Math.Abs(v);
            if (a > peak) peak = a;
            dst[off + i] += v * g;
        }
        if (peak > _peak) _peak = peak;
    }

    public void UpdateLevel()
    {
        float p = _peak; _peak = 0;
        Cfg.Level = DeviceRuntime.Smooth(Cfg.Level, Cfg.Muted ? 0 : p);
    }

    public void Dispose()
    {
        _chain = null;
        _cap?.Dispose();
        _cap = null;
        Cfg.Status = "";
        Cfg.Level = 0;
    }
}

/// A physical output that plays a copy of the mix.
sealed class MonitorRuntime : IDisposable
{
    public MonitorCfg Cfg { get; }
    readonly int _rate;
    readonly string _routerOutputId;
    BufferedWaveProvider? _buf;
    WasapiOut? _out;
    MMDevice? _dev;
    byte[] _bytes = new byte[0];

    public MonitorRuntime(MonitorCfg cfg, int rate, string routerOutputId)
    {
        Cfg = cfg; _rate = rate; _routerOutputId = routerOutputId;
        cfg.PropertyChanged += OnChanged;
    }

    void OnChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MonitorCfg.DeviceId)) { Stop(); TryStart(); }
    }

    public void TryStart()
    {
        if (_out != null) return;
        if (string.IsNullOrEmpty(Cfg.DeviceId)) { Cfg.Status = "Pick an output device."; return; }
        if (Cfg.DeviceId == _routerOutputId) { Cfg.Status = "That is the router's own output."; return; }
        try
        {
            var dev = Devices.Get(Cfg.DeviceId);
            if (dev == null) { Cfg.Status = "Device not available."; return; }
            _dev = dev;   // must outlive the WasapiOut: it plays through the device's AudioClient
            var buf = new BufferedWaveProvider(WaveFormat.CreateIeeeFloatWaveFormat(_rate, 2))
            {
                BufferDuration = TimeSpan.FromMilliseconds(300),
                DiscardOnBufferOverflow = true,
                ReadFully = true,
            };
            ISampleProvider sp = buf.ToSampleProvider();
            int devRate = dev.AudioClient.MixFormat.SampleRate;
            if (devRate != _rate) sp = new WdlResamplingSampleProvider(sp, devRate);
            sp = new GainProvider(sp, () => Cfg.On ? Cfg.Gain : 0f);
            var o = new WasapiOut(dev, AudioClientShareMode.Shared, true, 60);
            o.Init(new SampleToWaveProvider(sp));
            _buf = buf;
            _out = o;
            o.Play();
            Cfg.Status = "";
        }
        catch (Exception e)
        {
            Stop();
            Cfg.Status = e.Message;
        }
    }

    void Stop()
    {
        var o = _out;
        _out = null; _buf = null;
        try { o?.Stop(); } catch { }
        try { o?.Dispose(); } catch { }
        try { _dev?.Dispose(); } catch { }
        _dev = null;
    }

    public void Tick() { if (_out == null) TryStart(); }

    /// Called from the audio thread of the main output.
    public void Feed(float[] data, int off, int count)
    {
        var buf = _buf;
        if (buf == null || !Cfg.On) return;
        int bpf = 8, rate = _rate;
        if (buf.BufferedBytes > rate * 15 / 100 * bpf)
        {   // the monitor clock is slower than the router's: drop the oldest audio instead of lagging
            var junk = new byte[(buf.BufferedBytes - rate * 5 / 100 * bpf) / bpf * bpf];
            buf.Read(junk, 0, junk.Length);
        }
        int n = count * 4;
        if (_bytes.Length < n) _bytes = new byte[n];
        Buffer.BlockCopy(data, off * 4, _bytes, 0, n);
        buf.AddSamples(_bytes, 0, n);
    }

    public void Dispose()
    {
        Cfg.PropertyChanged -= OnChanged;
        Stop();
        Cfg.Status = "";
    }
}

sealed class GainProvider : ISampleProvider
{
    readonly ISampleProvider _src;
    readonly Func<float> _gain;
    public GainProvider(ISampleProvider src, Func<float> gain) { _src = src; _gain = gain; }
    public WaveFormat WaveFormat => _src.WaveFormat;
    public int Read(float[] buffer, int offset, int count)
    {
        int n = _src.Read(buffer, offset, count);
        float g = _gain();
        for (int i = 0; i < n; i++) buffer[offset + i] *= g;
        return n;
    }
}
