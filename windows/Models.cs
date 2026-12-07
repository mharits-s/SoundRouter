using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundRouter;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public enum SourceKind { App, Mic, System }

/// One input of a device: an app (process loopback), the whole system sound, or a microphone.
public class SourceCfg : Observable
{
    float _gain = 1;
    bool _muted;
    string _status = "";
    float _level;

    public Guid Id { get; set; } = Guid.NewGuid();
    public SourceKind Kind { get; set; }
    /// Process name (App), capture endpoint id (Mic), unused (System).
    public string Ref { get; set; } = "";
    public string Title { get; set; } = "";
    public float Gain { get => _gain; set => Set(ref _gain, Math.Clamp(value, 0f, 1f)); }
    public bool Muted { get => _muted; set => Set(ref _muted, value); }

    [JsonIgnore] public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    [JsonIgnore] public bool HasStatus => _status.Length > 0;
    [JsonIgnore] public float Level { get => _level; set => Set(ref _level, value); }
    [JsonIgnore]
    public string KindLabel => Kind switch { SourceKind.App => "APP", SourceKind.Mic => "MIC", _ => "SYSTEM" };
}

/// A physical output the mix is also played on, so you can hear it.
public class MonitorCfg : Observable
{
    float _gain = 1;
    bool _on = true;
    string _deviceId = "";
    string _status = "";

    public Guid Id { get; set; } = Guid.NewGuid();
    // null: a ComboBox pushes it when the selected device is unplugged; keep the choice for when it comes back
    public string DeviceId { get => _deviceId; set { if (value != null) Set(ref _deviceId, value); } }
    public float Gain { get => _gain; set => Set(ref _gain, Math.Clamp(value, 0f, 1f)); }
    public bool On { get => _on; set => Set(ref _on, value); }

    [JsonIgnore] public string Status { get => _status; set { if (Set(ref _status, value)) Raise(nameof(HasStatus)); } }
    [JsonIgnore] public bool HasStatus => _status.Length > 0;
}

/// A mix bus: sources -> volume -> EQ -> output (normally "CABLE Input" of VB-Cable), plus optional monitors.
public class DeviceCfg : Observable
{
    public const int EqBands = 5;
    public static readonly float[] EqFreqs = { 60, 250, 1000, 4000, 12000 };
    public const float EqRange = 12;
    public static readonly (string Name, float[] Db)[] EqPresets =
    {
        ("Flat", new float[] { 0, 0, 0, 0, 0 }), ("Bass Boost", new float[] { 6, 3, 0, 0, 0 }),
        ("Treble Boost", new float[] { 0, 0, 0, 3, 6 }), ("Vocal", new float[] { -3, -1, 3, 4, 0 }),
        ("Voice Clarity", new float[] { -6, -2, 1, 4, 2 }), ("Loudness", new float[] { 5, 2, -1, 2, 4 }),
    };

    string _name = "SoundRouter";
    bool _enabled = true;
    string _outputId = "";
    float _volume = 1;
    bool _eqOn = true;
    string _status = "";
    float _level;

    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }
    public bool Enabled { get => _enabled; set => Set(ref _enabled, value); }
    /// Render endpoint id the mix is sent to; empty = the first VB-Cable "CABLE Input" found.
    public string OutputId { get => _outputId; set { if (value != null) Set(ref _outputId, value); } }
    public float Volume { get => _volume; set => Set(ref _volume, Math.Clamp(value, 0f, 1f)); }
    public bool EqOn { get => _eqOn; set => Set(ref _eqOn, value); }
    public ObservableCollection<float> Eq { get; set; } = new(new float[EqBands]);
    public ObservableCollection<SourceCfg> Sources { get; set; } = new();
    public ObservableCollection<MonitorCfg> Monitors { get; set; } = new();

    [JsonIgnore] public string Status { get => _status; set => Set(ref _status, value); }
    [JsonIgnore] public float Level { get => _level; set => Set(ref _level, value); }

    public void SetEq(float[] db)
    {
        for (int i = 0; i < EqBands; i++) Eq[i] = i < db.Length ? db[i] : 0;
    }

    /// Repair anything a hand-edited or older config can get wrong.
    public void Sanitize()
    {
        Sources ??= new(); Monitors ??= new(); Eq ??= new();
        while (Eq.Count < EqBands) Eq.Add(0);
        while (Eq.Count > EqBands) Eq.RemoveAt(Eq.Count - 1);
        for (int i = 0; i < EqBands; i++) Eq[i] = Math.Clamp(Eq[i], -EqRange, EqRange);
        if (string.IsNullOrWhiteSpace(Name)) Name = "SoundRouter";
    }
}

public static class ConfigFile
{
    public const int Version = 1;

    public sealed class File
    {
        public int Version { get; set; } = ConfigFile.Version;
        public List<DeviceCfg> Devices { get; set; } = new();
    }

    static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SoundRouter", "config.json");

    public static string Serialize(IEnumerable<DeviceCfg> devs) =>
        JsonSerializer.Serialize(new File { Devices = devs.ToList() }, Opts);

    /// Never throws away a file it can't read: it is renamed to config.json.bak-<timestamp> first.
    public static List<DeviceCfg> Load(string path)
    {
        if (!System.IO.File.Exists(path)) return new();
        try
        {
            var f = JsonSerializer.Deserialize<File>(System.IO.File.ReadAllText(path), Opts);
            var devs = f?.Devices ?? new();
            var names = new HashSet<string>();
            foreach (var d in devs)
            {
                d.Sanitize();
                d.Name = UniqueName(d.Name, names);
                names.Add(d.Name);
            }
            return devs;
        }
        catch
        {
            try { System.IO.File.Move(path, path + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss")); } catch { }
            return new();
        }
    }

    public static void Save(string path, IEnumerable<DeviceCfg> devs)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        System.IO.File.WriteAllText(tmp, Serialize(devs));
        System.IO.File.Move(tmp, path, overwrite: true);
    }

    /// First of `baseName`, "baseName 2", "baseName 3"... not in `taken`.
    public static string UniqueName(string baseName, ISet<string> taken)
    {
        if (!taken.Contains(baseName)) return baseName;
        int n = 2;
        while (taken.Contains($"{baseName} {n}")) n++;
        return $"{baseName} {n}";
    }
}
