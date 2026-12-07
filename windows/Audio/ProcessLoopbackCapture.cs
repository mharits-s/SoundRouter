using System.Runtime.InteropServices;
using NAudio.Wave;

namespace SoundRouter.Audio;

/// A capture that feeds `Buffer` (raw bytes in `Format`).
public interface ICapture : IDisposable
{
    WaveFormat Format { get; }
    BufferedWaveProvider Buffer { get; }
    /// Set when the capture died on its own (device unplugged...).
    string? Error { get; }
    void Start();
}

/// Captures the audio of one app (and its child processes) with the Windows process-loopback API.
/// Needs Windows 10 21H2 (build 20348) or newer, including Windows 11.
public sealed class ProcessLoopbackCapture : ICapture
{
    const int AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000;
    const int AUDCLNT_STREAMFLAGS_EVENTCALLBACK = 0x00040000;
    const int AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM = unchecked((int)0x80000000);
    const int AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY = 0x08000000;
    const uint AUDCLNT_BUFFERFLAGS_SILENT = 0x2;

    readonly uint _pid;
    readonly AutoResetEvent _event = new(false);
    IAudioClient? _client;
    IAudioCaptureClient? _capture;
    Thread? _thread;
    volatile bool _stop;

    public WaveFormat Format { get; } = WaveFormat.CreateIeeeFloatWaveFormat(48000, 2);
    public BufferedWaveProvider Buffer { get; }
    public string? Error { get; private set; }

    public ProcessLoopbackCapture(uint processId)
    {
        _pid = processId;
        Buffer = new BufferedWaveProvider(Format)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
    }

    public void Start()
    {
        var client = Activate(_pid);
        var fmt = Marshal.AllocHGlobal(18);
        try
        {
            // WAVEFORMATEX: IEEE float, 2 channels, 48 kHz, 32 bit
            Marshal.WriteInt16(fmt, 0, 3);
            Marshal.WriteInt16(fmt, 2, 2);
            Marshal.WriteInt32(fmt, 4, 48000);
            Marshal.WriteInt32(fmt, 8, 48000 * 8);
            Marshal.WriteInt16(fmt, 12, 8);
            Marshal.WriteInt16(fmt, 14, 32);
            Marshal.WriteInt16(fmt, 16, 0);
            int flags = AUDCLNT_STREAMFLAGS_LOOPBACK | AUDCLNT_STREAMFLAGS_EVENTCALLBACK |
                        AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM | AUDCLNT_STREAMFLAGS_SRC_DEFAULT_QUALITY;
            Marshal.ThrowExceptionForHR(client.Initialize(0 /*shared*/, flags, 200000 /*20 ms*/, 0, fmt, IntPtr.Zero));
        }
        finally { Marshal.FreeHGlobal(fmt); }

        Marshal.ThrowExceptionForHR(client.SetEventHandle(_event.SafeWaitHandle.DangerousGetHandle()));
        var iid = typeof(IAudioCaptureClient).GUID;
        Marshal.ThrowExceptionForHR(client.GetService(ref iid, out var svc));
        _capture = (IAudioCaptureClient)svc;
        _client = client;
        Marshal.ThrowExceptionForHR(client.Start());

        _thread = new Thread(Loop) { IsBackground = true, Name = "ProcessLoopback", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    void Loop()
    {
        var bytes = new byte[8 * 4800];
        try
        {
            while (!_stop)
            {
                _event.WaitOne(100);
                while (!_stop && _capture!.GetNextPacketSize(out uint frames) == 0 && frames > 0)
                {
                    if (_capture.GetBuffer(out IntPtr data, out uint got, out uint flags, out _, out _) != 0) break;
                    int n = (int)got * 8;
                    if (bytes.Length < n) bytes = new byte[n];
                    if ((flags & AUDCLNT_BUFFERFLAGS_SILENT) != 0) Array.Clear(bytes, 0, n);
                    else Marshal.Copy(data, bytes, 0, n);
                    _capture.ReleaseBuffer(got);
                    Buffer.AddSamples(bytes, 0, n);
                }
            }
        }
        catch (Exception e) { Error = e.Message; }
    }

    public void Dispose()
    {
        _stop = true;
        try { _thread?.Join(500); } catch { }
        try { _client?.Stop(); } catch { }
        if (_capture != null) { try { Marshal.ReleaseComObject(_capture); } catch { } _capture = null; }
        if (_client != null) { try { Marshal.ReleaseComObject(_client); } catch { } _client = null; }
        _event.Dispose();
    }

    // ---- activation -------------------------------------------------------------------------------------------

    static IAudioClient Activate(uint pid)
    {
        var p = new AUDIOCLIENT_ACTIVATION_PARAMS { ActivationType = 1 /*PROCESS_LOOPBACK*/, TargetProcessId = pid, ProcessLoopbackMode = 0 /*include tree*/ };
        int size = Marshal.SizeOf<AUDIOCLIENT_ACTIVATION_PARAMS>();
        IntPtr blob = Marshal.AllocHGlobal(size);
        IntPtr pv = Marshal.AllocHGlobal(24);   // PROPVARIANT (x64): vt(2) pad(6) | cbSize(4) pad(4) pBlobData(8)
        try
        {
            Marshal.StructureToPtr(p, blob, false);
            Marshal.WriteInt64(pv, 0, 0); Marshal.WriteInt64(pv, 8, 0); Marshal.WriteInt64(pv, 16, 0);
            Marshal.WriteInt16(pv, 0, 65);            // VT_BLOB
            Marshal.WriteInt32(pv, 8, size);
            Marshal.WriteIntPtr(pv, 16, blob);

            var handler = new CompletionHandler();
            var iid = typeof(IAudioClient).GUID;
            ActivateAudioInterfaceAsync("VAD\\Process_Loopback", ref iid, pv, handler, out var op);
            if (!handler.Done.Wait(5000)) throw new TimeoutException("Windows did not answer the app-audio request.");
            op.GetActivateResult(out int hr, out object obj);
            Marshal.ThrowExceptionForHR(hr);
            return (IAudioClient)obj;
        }
        catch (COMException e) when ((uint)e.HResult == 0x80070057 || (uint)e.HResult == 0x80004002 || (uint)e.HResult == 0x8000FFFF)
        {
            throw new InvalidOperationException("Per-app capture needs Windows 10 21H2 or Windows 11.", e);
        }
        finally { Marshal.FreeHGlobal(pv); Marshal.FreeHGlobal(blob); }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct AUDIOCLIENT_ACTIVATION_PARAMS
    {
        public int ActivationType;        // AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK = 1
        public uint TargetProcessId;
        public int ProcessLoopbackMode;   // PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE = 0
    }

    [DllImport("Mmdevapi.dll", ExactSpelling = true, PreserveSig = false)]
    static extern void ActivateAudioInterfaceAsync(
        [MarshalAs(UnmanagedType.LPWStr)] string deviceInterfacePath,
        ref Guid riid,
        IntPtr activationParams,
        IActivateAudioInterfaceCompletionHandler completionHandler,
        out IActivateAudioInterfaceAsyncOperation activationOperation);

    [ClassInterface(ClassInterfaceType.None)]
    sealed class CompletionHandler : IActivateAudioInterfaceCompletionHandler, IAgileObject
    {
        public readonly ManualResetEventSlim Done = new(false);
        public void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation) => Done.Set();
    }

    [ComImport, Guid("41D949AB-9862-444A-80F6-C261334DA5EB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceCompletionHandler
    {
        void ActivateCompleted(IActivateAudioInterfaceAsyncOperation activateOperation);
    }

    [ComImport, Guid("72A22D78-CDE4-431D-B8CC-843A71199B6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IActivateAudioInterfaceAsyncOperation
    {
        void GetActivateResult(out int activateResult, [MarshalAs(UnmanagedType.IUnknown)] out object activatedInterface);
    }

    [ComImport, Guid("94ea2b94-e9cc-49e0-c0ff-ee64ca8f5b90"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAgileObject { }

    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, int streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long latency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultPeriod, out long minimumPeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }

    [ComImport, Guid("C8ADBD64-E71E-48a0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr data, out uint numFramesToRead, out uint flags, out ulong devicePosition, out ulong qpcPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint numFramesInNextPacket);
    }
}
