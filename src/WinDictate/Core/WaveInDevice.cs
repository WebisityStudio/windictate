using System.Runtime.InteropServices;

namespace WinDictate.Core;

/// <summary>
/// Microphone capture through winmm.dll, the waveIn audio API that is part of
/// Windows itself. No third-party audio library is involved.
///
/// Windows fills a ring of small buffers and signals an event; one background
/// thread hands them on strictly in the order they were filled. That thread also
/// stops and closes the device, so a driver that hangs while closing holds up
/// nobody else. The native buffers are overwritten with zeros before they are freed.
/// </summary>
internal sealed class WaveInDevice : IDisposable
{
    /// <summary>Receives captured audio on the capture thread. The array is reused: copy what is needed.</summary>
    public delegate void DataHandler(byte[] pcm, int count);

    private const int BufferMs = 30;

    /// <summary>Enough for about a quarter of a second, so a busy processor does not lose audio.</summary>
    private const int BufferCount = 8;

    private readonly DataHandler _onData;
    private readonly Action<string> _onFailed;
    private readonly AutoResetEvent _signal = new(false);
    private readonly ManualResetEventSlim _finished = new(false);
    private readonly IntPtr[] _headers = new IntPtr[BufferCount];
    private readonly IntPtr[] _data = new IntPtr[BufferCount];
    private byte[] _copy = Array.Empty<byte>();
    private IntPtr _device;
    private Thread? _thread;
    private int _next; // the buffer Windows fills next; capture thread only
    private volatile bool _stop;

    /// <param name="onData">Each filled buffer, on the capture thread.</param>
    /// <param name="onFailed">The device stopped without being asked to (unplugged, driver error); on the
    /// capture thread, at most once. The text holds codes only.</param>
    public WaveInDevice(DataHandler onData, Action<string> onFailed)
    {
        _onData = onData;
        _onFailed = onFailed;
    }

    /// <summary>Names of the capture devices present now, by waveIn index.</summary>
    public static IReadOnlyList<string> Names()
    {
        uint count = waveInGetNumDevs();
        var names = new List<string>((int)count);
        for (uint i = 0; i < count; i++)
        {
            // A device that went away in between keeps its place, so the other indexes stay right.
            uint result = waveInGetDevCapsW(i, out WAVEINCAPSW caps, (uint)Marshal.SizeOf<WAVEINCAPSW>());
            names.Add(result == 0 ? DisplayName(i, caps.szPname ?? "", AudioEndpoint.FriendlyName) : "");
        }
        return names;
    }

    internal static string DisplayName(uint index, string productName, Func<uint, string?> lookup)
    {
        if (productName.Length != MicrophoneSelector.ProductNameLimit) return productName;
        string? fullName = lookup(index);
        // A device may have changed between the two Windows calls.
        return fullName != null && MicrophoneSelector.IsExtension(productName, fullName)
            ? fullName : productName;
    }

    /// <summary>Opens the device (-1: the Windows default) and starts capturing 16-bit mono PCM.</summary>
    /// <exception cref="InvalidOperationException">Windows could not open or start it.</exception>
    public void Start(int deviceIndex, int sampleRate)
    {
        if (_thread != null) throw new InvalidOperationException("Already started");
        WAVEFORMATEX format = Pcm16Mono(sampleRate);
        Check(waveInOpen(out _device, unchecked((uint)deviceIndex), ref format,
            _signal.SafeWaitHandle.DangerousGetHandle(), IntPtr.Zero, CALLBACK_EVENT), "open");
        try
        {
            int bytes = sampleRate * BufferMs / 1000 * 2;
            _copy = new byte[bytes];
            for (int i = 0; i < BufferCount; i++)
            {
                _data[i] = Marshal.AllocHGlobal(bytes);
                _headers[i] = Marshal.AllocHGlobal(HeaderSize);
                Marshal.StructureToPtr(new WAVEHDR { lpData = _data[i], dwBufferLength = (uint)bytes }, _headers[i], false);
                Check(waveInPrepareHeader(_device, _headers[i], (uint)HeaderSize), "prepare");
                Check(waveInAddBuffer(_device, _headers[i], (uint)HeaderSize), "queue");
            }
            Check(waveInStart(_device), "start");
        }
        catch
        {
            Close();
            throw;
        }
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "WinDictate microphone",
            Priority = ThreadPriority.AboveNormal // speech recognition can keep every core busy meanwhile
        };
        _thread.Start();
    }

    /// <summary>
    /// Stops capturing. Everything recorded up to now has been handed on when this
    /// returns true; false means the driver did not finish in time.
    /// </summary>
    public bool Stop(int timeoutMs)
    {
        if (_thread == null) return true;
        _stop = true;
        try { _signal.Set(); } catch (ObjectDisposedException) { }
        return _finished.Wait(timeoutMs);
    }

    public void Dispose() => Stop(0); // the capture thread closes the device and frees everything

    // ----- Capture thread -----

    private void Run()
    {
        string? failure = null;
        try
        {
            while (!_stop && failure == null)
            {
                _signal.WaitOne();
                failure = HandOn(requeue: true);
            }
            if (failure == null)
            {
                // Stop marks the part-filled buffer as done and reset returns the rest, so the
                // last syllable before the shortcut was let go is handed on as well.
                waveInStop(_device);
                waveInReset(_device);
                HandOn(requeue: false);
            }
        }
        catch (Exception ex)
        {
            failure = $"{ex.GetType().Name} 0x{ex.HResult:X8}";
        }
        finally
        {
            Close();
            _finished.Set();
        }
        if (failure == null || _stop) return;
        try { _onFailed(failure); }
        catch (Exception ex) { Logger.Error($"Microphone failure handler failed: {ex.GetType().Name} 0x{ex.HResult:X8}"); }
    }

    /// <summary>Hands on the filled buffers, oldest first.</summary>
    /// <returns>What went wrong, or null.</returns>
    private string? HandOn(bool requeue)
    {
        for (int handled = 0; handled < BufferCount || requeue; handled++)
        {
            IntPtr header = _headers[_next];
            if ((Marshal.ReadInt32(header, FlagsOffset) & WHDR_DONE) == 0) return null;
            int count = Math.Min(Marshal.ReadInt32(header, RecordedOffset), _copy.Length);
            if (count > 0)
            {
                Marshal.Copy(_data[_next], _copy, 0, count);
                _onData(_copy, count);
            }
            if (requeue)
            {
                Marshal.WriteInt32(header, FlagsOffset, Marshal.ReadInt32(header, FlagsOffset) & ~WHDR_DONE);
                Marshal.WriteInt32(header, RecordedOffset, 0);
                uint result = waveInAddBuffer(_device, header, (uint)HeaderSize);
                if (result != 0) return $"waveIn queue error {result}"; // typically: the device was unplugged
            }
            _next = (_next + 1) % BufferCount;
            if (requeue && _stop) return null;
        }
        return null;
    }

    /// <summary>Closes the device, then overwrites and frees the buffers.</summary>
    private void Close()
    {
        waveInReset(_device);
        foreach (IntPtr header in _headers)
            if (header != IntPtr.Zero) waveInUnprepareHeader(_device, header, (uint)HeaderSize);
        uint closed = waveInClose(_device);
        Array.Clear(_copy);

        for (int i = 0; i < BufferCount; i++)
        {
            if (_data[i] != IntPtr.Zero) Marshal.Copy(_copy, 0, _data[i], _copy.Length); // zeros
            // If the driver still holds the device, it may still write here: leave the memory allocated.
            if (closed == WAVERR_STILLPLAYING) continue;
            Marshal.FreeHGlobal(_headers[i]);
            Marshal.FreeHGlobal(_data[i]);
            _headers[i] = _data[i] = IntPtr.Zero;
        }
        if (closed != WAVERR_STILLPLAYING) _signal.Dispose();
    }

    private static void Check(uint result, string step)
    {
        if (result != 0) throw new InvalidOperationException($"Windows could not {step} the microphone (waveIn error {result})");
    }

    private static WAVEFORMATEX Pcm16Mono(int sampleRate) => new()
    {
        wFormatTag = 1, // PCM
        nChannels = 1,
        nSamplesPerSec = (uint)sampleRate,
        nAvgBytesPerSec = (uint)sampleRate * 2,
        nBlockAlign = 2,
        wBitsPerSample = 16
    };

    /// <summary>Asks Windows whether a device takes this format, without opening it (for the Windows tests).</summary>
    internal static uint QueryFormat(int deviceIndex, int sampleRate)
    {
        WAVEFORMATEX format = Pcm16Mono(sampleRate);
        return waveInOpenQuery(IntPtr.Zero, unchecked((uint)deviceIndex), ref format, IntPtr.Zero, IntPtr.Zero, WAVE_FORMAT_QUERY);
    }

    // ----- winmm.dll (part of Windows) -----

    private const uint CALLBACK_EVENT = 0x00050000;
    private const uint WAVE_FORMAT_QUERY = 0x0001;
    private const int WHDR_DONE = 0x0001;
    private const uint WAVERR_STILLPLAYING = 33;

    private static readonly int HeaderSize = Marshal.SizeOf<WAVEHDR>();
    private static readonly int RecordedOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwBytesRecorded));
    private static readonly int FlagsOffset = (int)Marshal.OffsetOf<WAVEHDR>(nameof(WAVEHDR.dwFlags));

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    private struct WAVEFORMATEX
    {
        public ushort wFormatTag;
        public ushort nChannels;
        public uint nSamplesPerSec;
        public uint nAvgBytesPerSec;
        public ushort nBlockAlign;
        public ushort wBitsPerSample;
        public ushort cbSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WAVEHDR
    {
        public IntPtr lpData;
        public uint dwBufferLength;
        public uint dwBytesRecorded;
        public IntPtr dwUser;
        public uint dwFlags;
        public uint dwLoops;
        public IntPtr lpNext;
        public IntPtr reserved;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WAVEINCAPSW
    {
        public ushort wMid;
        public ushort wPid;
        public uint vDriverVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szPname;
        public uint dwFormats;
        public ushort wChannels;
        public ushort wReserved1;
    }

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInGetNumDevs();

    [DllImport("winmm.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint waveInGetDevCapsW(nuint deviceId, out WAVEINCAPSW caps, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInOpen(out IntPtr device, uint deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll", EntryPoint = "waveInOpen", ExactSpelling = true)]
    private static extern uint waveInOpenQuery(IntPtr device, uint deviceId, ref WAVEFORMATEX format, IntPtr callback, IntPtr instance, uint flags);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInPrepareHeader(IntPtr device, IntPtr header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInUnprepareHeader(IntPtr device, IntPtr header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInAddBuffer(IntPtr device, IntPtr header, uint size);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInStart(IntPtr device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInStop(IntPtr device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInReset(IntPtr device);

    [DllImport("winmm.dll", ExactSpelling = true)]
    private static extern uint waveInClose(IntPtr device);
}
