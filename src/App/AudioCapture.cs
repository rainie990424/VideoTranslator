using System.Diagnostics;
using NAudio.CoreAudioApi;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using VideoTranslator.Core;

namespace VideoTranslator.App;

/// <summary>
/// Captures what Windows is playing (WASAPI loopback) from the default output device,
/// and follows the default device when the user switches speakers or headphones.
/// </summary>
internal sealed class AudioCapture : IDisposable
{
    private readonly object _lock = new();
    private readonly Segmenter _segmenter;
    private readonly System.Threading.Timer _timer;
    private WasapiLoopbackCapture? _capture;
    private BufferedWaveProvider? _buffer;
    private ISampleProvider? _resampled;
    private string _deviceId = "";
    private long _lastData = Stopwatch.GetTimestamp();
    private long _lastDeviceCheck;
    private bool _flushed = true;
    private bool _disposed;

    public event Action<float[]>? SegmentReady;
    public event Action<string>? Status;
    /// <summary>Peak level of the latest audio, 0..1, so the user can see sound arriving.</summary>
    public volatile float Level;

    public AudioCapture(SegmenterOptions options)
    {
        _segmenter = new Segmenter(options);
        _segmenter.SegmentReady += s => SegmentReady?.Invoke(s);
        _timer = new System.Threading.Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public void Start()
    {
        lock (_lock) Open();
        _timer.Change(200, 200);
    }

    private static string DefaultDeviceId()
    {
        using var devices = new MMDeviceEnumerator();
        using var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        return device.ID;
    }

    private void Open()
    {
        using var devices = new MMDeviceEnumerator();
        var device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
        var capture = new WasapiLoopbackCapture(device);
        var buffer = new BufferedWaveProvider(capture.WaveFormat)
        {
            ReadFully = false,
            DiscardOnBufferOverflow = true,
            BufferDuration = TimeSpan.FromSeconds(10),
        };
        ISampleProvider samples = buffer.ToSampleProvider();
        if (samples.WaveFormat.Channels > 1) samples = new MonoMix(samples);
        _resampled = new WdlResamplingSampleProvider(samples, Wav.SampleRate);
        _buffer = buffer;
        capture.DataAvailable += OnData;
        capture.StartRecording();
        _capture = capture;
        _deviceId = device.ID;
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        lock (_lock)
        {
            if (_disposed || sender != _capture || e.BytesRecorded == 0) return;
            _buffer!.AddSamples(e.Buffer, 0, e.BytesRecorded);
            var block = new float[4096];
            float peak = 0;
            int n;
            while ((n = _resampled!.Read(block, 0, block.Length)) > 0)
            {
                for (int i = 0; i < n; i++) peak = Math.Max(peak, Math.Abs(block[i]));
                _segmenter.Add(block.AsSpan(0, n));
            }
            Level = peak;
            _lastData = Stopwatch.GetTimestamp();
            _flushed = false;
        }
    }

    private void Tick()
    {
        if (!Monitor.TryEnter(_lock)) return;
        try
        {
            if (_disposed) return;
            var idle = Stopwatch.GetElapsedTime(_lastData).TotalMilliseconds;
            // Loopback sends nothing at all while nothing is playing (e.g. video paused).
            if (!_flushed && idle > 800)
            {
                _segmenter.Flush();
                _flushed = true;
                Level = 0;
            }
            if (Stopwatch.GetElapsedTime(_lastDeviceCheck).TotalSeconds >= 2)
            {
                _lastDeviceCheck = Stopwatch.GetTimestamp();
                try
                {
                    if (_capture == null || _capture.CaptureState == CaptureState.Stopped || DefaultDeviceId() != _deviceId)
                    {
                        Close();
                        Open();
                        Status?.Invoke("已切換到目前的播放裝置");
                    }
                }
                catch (Exception e)
                {
                    Close();
                    Status?.Invoke("找不到可用的播放裝置，稍後再試：" + e.Message);
                }
            }
        }
        finally { Monitor.Exit(_lock); }
    }

    private void Close()
    {
        var capture = _capture;
        _capture = null;
        if (capture == null) return;
        capture.DataAvailable -= OnData;
        // Stopping waits for the capture thread, which may be waiting for our lock,
        // so it is done on another thread.
        Task.Run(() =>
        {
            try { capture.StopRecording(); capture.Dispose(); }
            catch (Exception e) { Debug.WriteLine(e); }
        });
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            Close();
        }
        _timer.Dispose();
    }

    private sealed class MonoMix(ISampleProvider source) : ISampleProvider
    {
        private float[] _temp = Array.Empty<float>();
        public WaveFormat WaveFormat { get; } =
            WaveFormat.CreateIeeeFloatWaveFormat(source.WaveFormat.SampleRate, 1);

        public int Read(float[] buffer, int offset, int count)
        {
            int channels = source.WaveFormat.Channels;
            if (_temp.Length < count * channels) _temp = new float[count * channels];
            int frames = source.Read(_temp, 0, count * channels) / channels;
            // Surround sound keeps dialogue in the centre, so average only the front channels.
            int used = Math.Min(channels, 3);
            for (int f = 0; f < frames; f++)
            {
                float sum = 0;
                for (int c = 0; c < used; c++) sum += _temp[f * channels + c];
                buffer[offset + f] = sum / used;
            }
            return frames;
        }
    }
}
