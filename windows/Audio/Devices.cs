using System.Diagnostics;
using NAudio.CoreAudioApi;

namespace SoundRouter.Audio;

public sealed record Endpoint(string Id, string Name, bool IsCable);
public sealed record AppInfo(string ProcessName, string Title, bool HasAudio);

/// Enumeration of Windows audio endpoints and running apps.
public static class Devices
{
    static readonly MMDeviceEnumerator Enumerator = new();

    /// "CABLE Input (VB-Audio Virtual Cable)", "CABLE-A Input (VB-Audio ...)" ...
    public static bool LooksLikeCable(string name) =>
        name.Contains("VB-Audio", StringComparison.OrdinalIgnoreCase) ||
        name.StartsWith("CABLE", StringComparison.OrdinalIgnoreCase);

    static List<Endpoint> List(DataFlow flow)
    {
        var r = new List<Endpoint>();
        try
        {
            foreach (var d in Enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active))
            {
                using (d) r.Add(new Endpoint(d.ID, d.FriendlyName, LooksLikeCable(d.FriendlyName)));
            }
        }
        catch { }
        return r;
    }

    public static List<Endpoint> Outputs() => List(DataFlow.Render);

    /// Microphones to offer as a source. VB-Cable's own capture side ("CABLE Output") is left out:
    /// it carries what SoundRouter sends to the cable, so using it as a source would be a feedback loop.
    public static List<Endpoint> Inputs() => List(DataFlow.Capture).Where(e => !e.IsCable).ToList();

    public static bool CableInstalled => Outputs().Any(e => e.IsCable);

    public static MMDevice? Get(string id)
    {
        if (string.IsNullOrEmpty(id)) return null;
        try
        {
            var d = Enumerator.GetDevice(id);
            return d.State == DeviceState.Active ? d : null;
        }
        catch { return null; }
    }

    /// The output a device with `outputId` sends to: that endpoint, or the first VB-Cable input when empty.
    public static MMDevice? ResolveOutput(string outputId)
    {
        if (!string.IsNullOrEmpty(outputId)) return Get(outputId);
        var cable = Outputs().FirstOrDefault(e => e.IsCable);
        return cable == null ? null : Get(cable.Id);
    }

    public static MMDevice? DefaultRender()
    {
        try { return Enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch { return null; }
    }

    /// Apps that have an audio session on any output, then other apps with a window (they may start playing later).
    public static List<AppInfo> RunningApps()
    {
        var withAudio = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
        int self = Environment.ProcessId;
        try
        {
            foreach (var dev in Enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active))
            {
                using (dev)
                {
                    try
                    {
                        var sessions = dev.AudioSessionManager.Sessions;
                        for (int i = 0; i < sessions.Count; i++)
                        {
                            var pid = (int)sessions[i].GetProcessID;
                            if (pid == 0 || pid == self) continue;
                            try
                            {
                                using var p = Process.GetProcessById(pid);
                                var title = p.MainWindowTitle;
                                if (!withAudio.ContainsKey(p.ProcessName))
                                    withAudio[p.ProcessName] = new AppInfo(p.ProcessName, title, true);
                            }
                            catch { }
                        }
                    }
                    catch { }
                }
            }
        }
        catch { }

        var result = withAudio.Values.OrderBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase).ToList();
        try
        {
            var others = new Dictionary<string, AppInfo>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in Process.GetProcesses())
            {
                using (p)
                {
                    try
                    {
                        if (p.Id == self || p.MainWindowHandle == IntPtr.Zero || string.IsNullOrEmpty(p.MainWindowTitle)) continue;
                        if (withAudio.ContainsKey(p.ProcessName) || others.ContainsKey(p.ProcessName)) continue;
                        others[p.ProcessName] = new AppInfo(p.ProcessName, p.MainWindowTitle, false);
                    }
                    catch { }
                }
            }
            result.AddRange(others.Values.OrderBy(a => a.ProcessName, StringComparer.OrdinalIgnoreCase));
        }
        catch { }
        return result;
    }

    /// Root process of an app by name: the oldest one, so its whole process tree is captured
    /// (Chrome, Edge, Discord... play audio from a child process).
    public static uint? FindPid(string processName)
    {
        try
        {
            var procs = Process.GetProcessesByName(processName);
            try
            {
                Process? best = null;
                foreach (var p in procs)
                {
                    try { if (best == null || p.StartTime < best.StartTime) best = p; } catch { }
                }
                return best == null ? null : (uint)best.Id;
            }
            finally { foreach (var p in procs) p.Dispose(); }
        }
        catch { return null; }
    }
}
