using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace SoundRouter.Audio;

/// Mic or system-sound (loopback) capture through NAudio's WASAPI wrappers.
public sealed class WasapiSource : ICapture
{
    readonly IWaveIn _cap;

    WasapiSource(IWaveIn cap)
    {
        _cap = cap;
        Buffer = new BufferedWaveProvider(cap.WaveFormat)
        {
            BufferDuration = TimeSpan.FromMilliseconds(500),
            DiscardOnBufferOverflow = true,
            ReadFully = true,
        };
        cap.DataAvailable += (_, e) => Buffer.AddSamples(e.Buffer, 0, e.BytesRecorded);
        cap.RecordingStopped += (_, e) => { if (e.Exception != null) Error = e.Exception.Message; };
    }

    public WaveFormat Format => _cap.WaveFormat;
    public BufferedWaveProvider Buffer { get; }
    public string? Error { get; private set; }

    public static WasapiSource Mic(MMDevice device) => new(new WasapiCapture(device, true, 30));
    public static WasapiSource Loopback(MMDevice device) => new(new WasapiLoopbackCapture(device));

    public void Start() => _cap.StartRecording();

    public void Dispose()
    {
        try { _cap.StopRecording(); } catch { }
        _cap.Dispose();
    }
}

/// Raw captured bytes (float32 / int16 / int24 / int32, any channel count) -> stereo float samples.
/// A mono source feeds both sides. Keeps latency low: when more than ~120 ms piled up (the capture and the
/// output run on different clocks), the oldest audio is dropped.
public sealed class FrameReader : ISampleProvider
{
    readonly BufferedWaveProvider _buf;
    readonly int _channels, _bytesPerSample, _blockAlign;
    readonly bool _float;
    byte[] _tmp = new byte[0];

    public WaveFormat WaveFormat { get; }

    public FrameReader(BufferedWaveProvider buf, WaveFormat src)
    {
        _buf = buf;
        _channels = Math.Max(1, src.Channels);
        _bytesPerSample = Math.Max(1, src.BitsPerSample / 8);
        _blockAlign = _channels * _bytesPerSample;
        _float = src.Encoding == WaveFormatEncoding.IeeeFloat ||
                 (src is WaveFormatExtensible ext && ext.SubFormat == new Guid("00000003-0000-0010-8000-00aa00389b71"));
        WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(src.SampleRate, 2);
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int frames = count / 2;
        int rate = WaveFormat.SampleRate;

        int maxBytes = rate * 12 / 100 * _blockAlign, keepBytes = rate * 4 / 100 * _blockAlign;
        int queued = _buf.BufferedBytes;
        if (queued > maxBytes)
        {
            int drop = (queued - keepBytes) / _blockAlign * _blockAlign;
            if (_tmp.Length < drop) _tmp = new byte[drop];
            _buf.Read(_tmp, 0, drop);
        }

        int need = frames * _blockAlign;
        if (_tmp.Length < need) _tmp = new byte[need];
        _buf.Read(_tmp, 0, need);   // ReadFully: pads with silence when the capture has not delivered yet

        for (int i = 0; i < frames; i++)
        {
            int p = i * _blockAlign;
            float l = Sample(p), r = _channels > 1 ? Sample(p + _bytesPerSample) : l;
            buffer[offset + 2 * i] = l;
            buffer[offset + 2 * i + 1] = r;
        }
        return frames * 2;
    }

    float Sample(int p) => _bytesPerSample switch
    {
        4 when _float => BitConverter.ToSingle(_tmp, p),
        4 => BitConverter.ToInt32(_tmp, p) / 2147483648f,
        3 => (((_tmp[p + 2] << 24) | (_tmp[p + 1] << 16) | (_tmp[p] << 8)) >> 8) / 8388608f,
        2 => BitConverter.ToInt16(_tmp, p) / 32768f,
        _ => (_tmp[p] - 128) / 128f,
    };
}
