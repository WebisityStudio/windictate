namespace WinDictate.Core;

/// <summary>
/// Records microphone audio to an in-memory 16 kHz mono 16-bit WAV, which is
/// the input format the speech pipeline expects. One instance per dictation session.
/// Audio never touches disk. Capture itself is Windows' own (<see cref="WaveInDevice"/>).
/// </summary>
public sealed class AudioRecorder : IAudioCapture
{
    public event Action<float>? LevelChanged; // peak level 0..1 per buffer
    public event Action? CaptureStarted;      // first buffer arrived: the device really is recording
    public event Action? CaptureLost;         // the device stopped on its own while recording

    // Allow Bluetooth headsets extra time to switch profiles on first use.
    private const int FirstBufferLimitMs = 5000;
    private const int StallLimitMs = 2000;

    /// <summary>How long to wait for the driver to hand over the last buffers.</summary>
    private const int StopLimitMs = 1500;

    private readonly object _writeLock = new();
    internal bool MeasureOnly { get; init; }
    private readonly PcmBuffer _pcm = new();
    private readonly List<AudioLevel> _levels = new();
    private WaveInDevice? _device;
    private long _sampleCount;
    private bool _stopping;
    private volatile bool _stopRequested;   // Stop or Dispose was called: a stop is expected
    private long? _lastDataTick;             // Environment.TickCount64 of the latest buffer
    private int _lostRaised;
    private System.Threading.Timer? _stallTimer;

    /// <summary>Product names of the current waveIn capture devices, by index.</summary>
    public static IReadOnlyList<string> DeviceNames() => WaveInDevice.Names();

    /// <summary>
    /// The device index to record from for these settings: the saved microphone
    /// by name wherever it is now, or the system default when it is missing.
    /// </summary>
    public static int ResolveDevice(AppSettings settings)
    {
        if (settings.MicDeviceIndex == MicrophoneSelector.SystemDefault &&
            string.IsNullOrWhiteSpace(settings.MicDeviceName))
            return MicrophoneSelector.SystemDefault;
        var devices = DeviceNames();
        int selected = MicrophoneSelector.Resolve(settings.MicDeviceName, settings.MicDeviceIndex, devices);
        if (selected == MicrophoneSelector.SystemDefault && !string.IsNullOrWhiteSpace(settings.MicDeviceName))
            Logger.Warn("Chosen microphone is unavailable or ambiguous, recording from the system default");
        return selected;
    }

    public void Start(int deviceIndex)
    {
        var device = new WaveInDevice(OnData, OnDeviceFailed);
        device.Start(deviceIndex, SpeechGate.SampleRate);
        _device = device;
        long openedAt = Environment.TickCount64;
        _stallTimer = new System.Threading.Timer(_ => CheckForStall(openedAt, Environment.TickCount64), null, 500, 500);
    }

    /// <summary>Not asked to stop: the device was unplugged or disabled, or its driver failed.</summary>
    private void OnDeviceFailed(string detail)
    {
        if (!_stopRequested) RaiseLost($"Microphone stopped while recording ({detail})");
    }

    internal void CheckForStall(long openedAt, long now)
    {
        lock (_writeLock)
        {
            if (_stopRequested) return;
            int limit = _lastDataTick.HasValue ? StallLimitMs : FirstBufferLimitMs;
            if (now - (_lastDataTick ?? openedAt) < limit) return;
        }
        RaiseLost("Microphone did not deliver audio in time");
    }

    private void RaiseLost(string reason)
    {
        if (Interlocked.Exchange(ref _lostRaised, 1) != 0) return;
        _stallTimer?.Dispose();
        Logger.Warn(reason);
        CaptureLost?.Invoke();
    }

    internal void OnData(byte[] buffer, int count)
    {
        float peak = 0;
        bool firstAudio = false;
        lock (_writeLock)
        {
            if (_stopping) return;
            if (!MeasureOnly) _pcm.Append(buffer.AsSpan(0, count));
            double sumAbs = 0;
            int samples = 0;
            for (int i = 0; i + 1 < count; i += 2)
            {
                short sample = BitConverter.ToInt16(buffer, i);
                float abs = Math.Abs((int)sample) / 32768f;
                if (abs > peak) peak = abs;
                sumAbs += abs;
                samples++;
            }
            if (samples > 0)
            {
                if (!MeasureOnly) _levels.Add(new AudioLevel(samples, (float)(sumAbs / samples)));
                _sampleCount += samples;
                // Starting can return well before audio flows (Bluetooth headsets
                // switching profile), so the first buffer is the real start.
                firstAudio = !_lastDataTick.HasValue;
                _lastDataTick = Environment.TickCount64;
            }
        }
        // Raised outside the lock: handlers take the controller's lock.
        if (firstAudio) CaptureStarted?.Invoke();
        LevelChanged?.Invoke(peak);
    }

    public RecordingResult Stop()
    {
        if (_device == null) throw new InvalidOperationException("Recorder was not started");

        _stopRequested = true;
        _stallTimer?.Dispose();
        if (!_device.Stop(StopLimitMs)) Logger.Warn($"The microphone did not stop within {StopLimitMs} ms");

        lock (_writeLock)
        {
            _stopping = true;
            double duration = _sampleCount / (double)SpeechGate.SampleRate;
            byte[] audio = _pcm.ToWav(SpeechGate.SampleRate);
            _pcm.Clear(); // the caller's copy is the only one left; it clears that after use
            return new RecordingResult(audio, duration, _levels.ToArray());
        }
    }

    public void Dispose()
    {
        _stopRequested = true;
        _stallTimer?.Dispose();
        _device?.Dispose();
        lock (_writeLock)
        {
            _stopping = true;
            _pcm.Clear();
        }
    }
}
