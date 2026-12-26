using System.Runtime.InteropServices;

namespace WinDictate.Core;

/// <summary>
/// Puts a dictation on the clipboard for one paste, using Windows' delayed
/// rendering: the clipboard only announces that text is available, and Windows
/// asks WinDictate for it at the moment an application reads it. That tells
/// WinDictate exactly when the target application has taken the text, so the
/// user's own clipboard is put back only afterwards, never while a busy
/// application is still about to paste. If the target never reads it (the
/// cursor was not in a text field), the dictation is simply left on the
/// clipboard instead.
///
/// The offer lives on its own STA thread with a message-only window, which owns
/// the clipboard while the offer is open and answers Windows' render requests.
/// A read after Ctrl+V was sent counts as the paste, whichever process makes
/// it (Teams and the new Outlook read through a separate WebView2 process). If
/// another program reads the text before Ctrl+V (a clipboard manager), later
/// reads can no longer be seen, and the caller falls back to a fixed wait. If
/// another program puts something new on the clipboard, that is never
/// overwritten. Clipboard contents are never logged.
/// </summary>
internal sealed class ClipboardOffer : IPasteOffer
{
    private static readonly TimeSpan OpenLimit = TimeSpan.FromSeconds(2);

    /// <summary>A pause after the offer appears, so programs that read every new clipboard
    /// content at once do it before Ctrl+V and are not mistaken for the paste.</summary>
    private const int SettleMs = 50;

    private readonly string _text;
    private readonly TaskCompletionSource<bool> _opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _readAfterPaste = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _replaced = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Queue<Action<bool>> _work = new();
    private readonly long? _expected;
    private readonly string? _previous;
    private IntPtr _window;
    private volatile bool _replacedBySomeoneElse; // another program put new content on the clipboard
    private volatile bool _closed;
    private volatile bool _pasteSent;
    private volatile bool _readBeforePaste;  // rendered for someone else first: later reads are invisible
    private volatile bool _promised;         // the text is announced on the clipboard but not rendered yet
    private bool _withdrawOnClose; // only an explicit keep or replacement commits the offer

    private ClipboardOffer(string text, long? expected = null, string? previous = null)
    {
        _text = text;
        _expected = expected;
        _previous = previous;
    }

    public bool? IsCurrent => !_closed && !_replacedBySomeoneElse && Win32.GetClipboardOwner() == _window;
    private long _written = -1;
    public long? WrittenSequence
    {
        get { long value = Volatile.Read(ref _written); return value < 0 ? null : value; }
        private set => Volatile.Write(ref _written, value ?? -1);
    }

    /// <summary>The sequence check and write share a single open clipboard interval.</summary>
    public static Task<ClipboardWrite> ChangeAsync(long expected, string? text, string? rollback,
        Func<uint, IntPtr, IntPtr>? publish = null) =>
        ClipboardAccess.RunAsync<ClipboardWrite>(() =>
        {
            var owner = new ClipboardOffer(text ?? "");
            owner._window = Win32.CreateMessageWindow(owner);
            if (owner._window == IntPtr.Zero) return default;
            try
            {
                // Registration can fail even before we need the clipboard lock.
                // Do not empty the original if we cannot mark the replacement.
                var markers = text == null ? null : RegisterPrivacyFormats();
                if (text != null && markers == null) return default;
                if (!owner.OpenClipboardWithRetry()) return default;
                ClipboardWriteStatus status = ClipboardWriteStatus.Published;
                try
                {
                    if (NativeMethods.GetClipboardSequenceNumber() != expected || !Win32.EmptyClipboard()) return default;
                    if (text != null && (!PutPrivacyMarkers(markers, publish) || !PutText(text, publish)))
                    {
                        // The lock still excludes other writers. Discard partial
                        // markers, then restore only with all three privacy flags.
                        Win32.InOwnReplace = true;
                        status = Win32.EmptyClipboard() && (rollback == null ||
                            (PutPrivacyMarkers(markers, publish) && PutText(rollback, publish)))
                            ? ClipboardWriteStatus.Restored : ClipboardWriteStatus.Emptied;
                    }
                }
                finally
                {
                    Win32.InOwnReplace = false;
                    Win32.CloseClipboard();
                }
                return owner.PublishedSequence() is long sequence ? new(status, sequence) : default;
            }
            finally
            {
                Win32.DestroyWindow(owner._window);
                Win32.Forget(owner._window);
            }
        }, default, "Conditional clipboard write", write: true);

    public static async Task<IPasteOffer?> OpenAsync(string text, long? expected = null, string? previous = null)
    {
        var offer = new ClipboardOffer(text, expected, previous);
        var thread = new Thread(offer.Run) { IsBackground = true, Name = "WinDictate paste offer" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        var opened = await Task.WhenAny(offer._opened.Task, Task.Delay(OpenLimit)).ConfigureAwait(false);
        if (opened != offer._opened.Task || !await offer._opened.Task.ConfigureAwait(false))
        {
            offer.Dispose();
            return null;
        }
        await Task.Delay(SettleMs).ConfigureAwait(false);
        return offer;
    }

    public void PasteSent() => _pasteSent = true;

    // A rendered but uncommitted offer must not become the next paste's original copy.
    internal static async Task<bool> WaitForWithdrawalsAsync()
    {
        Task settled = Win32.PendingWithdrawals();
        if (settled.IsCompleted) return true;
        return await Task.WhenAny(settled, Task.Delay(1000)).ConfigureAwait(false) == settled;
    }

    public async Task<PasteRead> WaitForReadAsync(int timeoutMs)
    {
        if (_readBeforePaste && !_readAfterPaste.Task.IsCompleted)
        {
            Logger.Info("Another program read the clipboard before the paste; the paste's own read cannot be seen");
            return PasteRead.Unknown;
        }
        await Task.WhenAny(_readAfterPaste.Task, _replaced.Task, Task.Delay(Math.Max(0, timeoutMs))).ConfigureAwait(false);
        if (_readAfterPaste.Task.IsCompleted) return PasteRead.Read;
        return _replacedBySomeoneElse ? PasteRead.Replaced : PasteRead.NotRead;
    }

    // Windows may add text formats as CloseClipboard returns. Sample afterwards,
    // then check the owner so a racing user copy can never be marked for cleanup.
    private long? PublishedSequence()
    {
        long sequence = NativeMethods.GetClipboardSequenceNumber();
        return !_replacedBySomeoneElse && Win32.GetClipboardOwner() == _window ? sequence : null;
    }

    public Task<ReplaceResult> ReplaceWithAsync(string? text) => OnThread(() =>
    {
        if (_replacedBySomeoneElse) return ReplaceResult.LeftAlone;
        if (!OpenClipboardWithRetry()) return ReplaceResult.Failed;
        try
        {
            if (_replacedBySomeoneElse || Win32.GetClipboardOwner() != _window) return ReplaceResult.LeftAlone;
            if (!Win32.EmptyClipboard()) return ReplaceResult.Failed;
            _promised = false;
            if (text != null && (!PutPrivacyMarkers() || !PutText(text))) return ReplaceResult.Failed;
        }
        finally { Win32.CloseClipboard(); }
        _withdrawOnClose = false;
        WrittenSequence = PublishedSequence();
        return WrittenSequence.HasValue ? ReplaceResult.Replaced : ReplaceResult.LeftAlone;
    }, ReplaceResult.Failed);

    public Task<bool> KeepAsync() => OnThread(() =>
    {
        if (_replacedBySomeoneElse || !OpenClipboardWithRetry()) return false;
        try
        {
            if (_replacedBySomeoneElse || Win32.GetClipboardOwner() != _window) return false;
            if (_promised && !PutText(_text)) return false;
            if (!Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT)) return false;
            _promised = false;
        }
        finally { Win32.CloseClipboard(); }
        _withdrawOnClose = false;
        WrittenSequence = PublishedSequence();
        return WrittenSequence.HasValue;
    }, false);

    public void Dispose()
    {
        lock (_work)
        {
            if (_closed) return;
            _closed = true;
            if (_window != IntPtr.Zero) Win32.PostMessageW(_window, Win32.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        }
        _opened.TrySetResult(false);
    }

    // ----- The offer's own thread -----

    private void Run()
    {
        try
        {
            _window = Win32.CreateMessageWindow(this);
            // Arm the owner's retry path before touching a user's clipboard. It
            // also services a close request if posting WM_CLOSE fails.
            if (_window == IntPtr.Zero || Win32.SetTimer(_window, 1, 100, IntPtr.Zero) == 0 ||
                !OpenClipboardWithRetry())
            {
                _opened.TrySetResult(false);
                if (_window != IntPtr.Zero) Win32.DestroyWindow(_window);
                return;
            }
            bool ok = false;
            try
            {
                if (!_closed && (_expected == null || NativeMethods.GetClipboardSequenceNumber() == _expected)
                    && Win32.EmptyClipboard())
                {
                    _withdrawOnClose = true;
                    if (PutPrivacyMarkers())
                    {
                        // Delayed rendering returns NULL even on success. Check the advertised format.
                        Win32.SetClipboardData(Win32.CF_UNICODETEXT, IntPtr.Zero);
                        ok = Win32.IsClipboardFormatAvailable(Win32.CF_UNICODETEXT);
                    }
                    _promised = ok;
                }
            }
            finally { Win32.CloseClipboard(); }
            if (!ok || _closed)
            {
                _closed = true;
                _opened.TrySetResult(false);
                if (CloseWhenSafe()) return;
            }
            else _opened.TrySetResult(true);

            while (NativeMethods.GetMessageW(out var message, IntPtr.Zero, 0, 0) > 0)
            {
                NativeMethods.TranslateMessage(ref message);
                NativeMethods.DispatchMessageW(ref message);
            }
        }
        catch (Exception ex)
        {
            Logger.Error($"Paste offer failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
            _opened.TrySetResult(false);
        }
        finally
        {
            lock (_work)
            {
                _closed = true;
                while (_work.TryDequeue(out var pending)) pending(false);
            }
            try
            {
                if (_window != IntPtr.Zero)
                {
                    TryWithdraw();
                    Win32.DestroyWindow(_window);
                }
            }
            finally
            {
                Win32.Forget(_window);
                _finished.TrySetResult();
            }
        }
    }

    /// <summary>Window messages for the offer's window, on the offer's thread.</summary>
    internal IntPtr HandleMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
    {
        switch (message)
        {
            case Win32.WM_RENDERFORMAT:
                // Someone is reading the text (the clipboard is open for them: do not open it).
                if (!_closed && _promised && (uint)wParam.ToInt64() == Win32.CF_UNICODETEXT)
                {
                    if (!PutText(_text)) return IntPtr.Zero;
                    _promised = false;
                    if (_pasteSent) _readAfterPaste.TrySetResult();
                    else _readBeforePaste = true;
                }
                return IntPtr.Zero;

            case Win32.WM_RENDERALLFORMATS:
                // Never publish an uncommitted transcript as a side effect of disposal.
                TryWithdraw();
                return IntPtr.Zero;

            case Win32.WM_DESTROYCLIPBOARD:
                // Emptied by whoever is putting something new on it (or by us, replacing it).
                _promised = false;
                if (!Win32.InOwnReplace)
                {
                    _replacedBySomeoneElse = true;
                    _replaced.TrySetResult();
                }
                return IntPtr.Zero;

            case Win32.WM_APP_RUN:
                while (true)
                {
                    Action<bool>? pending;
                    lock (_work) if (!_work.TryDequeue(out pending)) break;
                    pending(!_closed);
                }
                return IntPtr.Zero;

            case Win32.WM_CLOSE:
            case Win32.WM_TIMER when _closed:
                _closed = true;
                CloseWhenSafe();
                return IntPtr.Zero;

            case Win32.WM_DESTROY:
                Win32.Forget(window);
                _window = IntPtr.Zero;
                Win32.PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return Win32.DefWindowProcW(window, message, wParam, lParam);
    }

    /// <summary>Runs <paramref name="action"/> on the offer's thread (clipboard calls belong there).</summary>
    private Task<T> OnThread<T>(Func<T> action, T failed)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_work)
        {
            // Post while holding the queue lock. The owner cannot dequeue before
            // registration, and a failed post never schedules a clipboard operation.
            if (_closed || _window == IntPtr.Zero ||
                !Win32.PostMessageW(_window, Win32.WM_APP_RUN, IntPtr.Zero, IntPtr.Zero))
                return Task.FromResult(failed);
            _work.Enqueue(run =>
            {
                if (!run) { done.TrySetResult(failed); return; }
                try
                {
                    Win32.InOwnReplace = true;
                    done.TrySetResult(action());
                }
                catch (Exception ex)
                {
                    Logger.Warn($"Paste offer step failed: {ex.GetType().Name} 0x{ex.HResult:X8}");
                    done.TrySetResult(failed);
                }
                finally { Win32.InOwnReplace = false; }
            });
        }
        return done.Task;
    }

    // Keep the owner alive while a reader holds the clipboard. Closing a
    // delayed promise before restoring the original can leave it empty.
    private bool CloseWhenSafe()
    {
        if (!TryWithdraw()) return false;
        Win32.DestroyWindow(_window);
        return true;
    }

    private bool TryWithdraw()
    {
        if (!_withdrawOnClose || _replacedBySomeoneElse || Win32.GetClipboardOwner() != _window) return true;
        if (!Win32.OpenClipboard(_window)) return false;
        try
        {
            if (_replacedBySomeoneElse || Win32.GetClipboardOwner() != _window) return true;
            Win32.InOwnReplace = true;
            if (!Win32.EmptyClipboard()) return false;
            _promised = false;
            if (_previous != null && (!PutPrivacyMarkers() || !PutText(_previous))) return false;
            _withdrawOnClose = false;
            return true;
        }
        finally
        {
            Win32.InOwnReplace = false;
            Win32.CloseClipboard();
        }
    }

    private bool OpenClipboardWithRetry()
    {
        for (int attempt = 0; attempt < 20; attempt++)
        {
            if (Win32.OpenClipboard(_window)) return true;
            Thread.Sleep(15); // another program has it open for a moment
        }
        return false;
    }

    /// <summary>Puts <paramref name="text"/> on the open clipboard as Unicode text.</summary>
    private static bool PutText(string text, Func<uint, IntPtr, IntPtr>? publish = null)
    {
        IntPtr memory = Win32.CopyToGlobal(text);
        if (memory == IntPtr.Zero) return false;
        if ((publish ?? Win32.SetClipboardData)(Win32.CF_UNICODETEXT, memory) != IntPtr.Zero) return true;
        Win32.GlobalFree(memory); // not taken by the clipboard
        return false;
    }

    private static (uint Id, int Value)[]? RegisterPrivacyFormats()
    {
        var formats = new[]
        {
            (Id: Win32.RegisterClipboardFormatW(ClipboardAccess.ExcludeFromMonitoring), Value: 1),
            (Id: Win32.RegisterClipboardFormatW(ClipboardAccess.CanIncludeInHistory), Value: 0),
            (Id: Win32.RegisterClipboardFormatW(ClipboardAccess.CanUploadToCloud), Value: 0)
        };
        return formats.Any(marker => marker.Id == 0) ? null : formats;
    }

    /// <summary>Marks the content so Windows clipboard history and cloud clipboard leave it out.</summary>
    private static bool PutPrivacyMarkers((uint Id, int Value)[]? formats = null, Func<uint, IntPtr, IntPtr>? publish = null)
    {
        formats ??= RegisterPrivacyFormats();
        if (formats == null) return false;
        foreach (var (id, value) in formats)
        {
            IntPtr memory = Win32.CopyToGlobal(BitConverter.GetBytes(value));
            if (memory == IntPtr.Zero) return false;
            if ((publish ?? Win32.SetClipboardData)(id, memory) == IntPtr.Zero)
            {
                Win32.GlobalFree(memory);
                return false;
            }
        }
        return true;
    }

    // ----- Win32 -----

    private static class Win32
    {
        public const uint CF_UNICODETEXT = 13;
        public const uint WM_DESTROY = 0x0002;
        public const uint WM_CLOSE = 0x0010;
        public const uint WM_TIMER = 0x0113;
        public const uint WM_RENDERFORMAT = 0x0305;
        public const uint WM_RENDERALLFORMATS = 0x0306;
        public const uint WM_DESTROYCLIPBOARD = 0x0307;
        public const uint WM_APP_RUN = 0x8000 + 0x31; // WM_APP + n
        private static readonly IntPtr HWND_MESSAGE = new(-3);
        private const uint GMEM_MOVEABLE = 0x0002;

        // Set while the offer's own thread is emptying the clipboard to replace its content.
        [ThreadStatic] public static bool InOwnReplace;

        private static readonly object Sync = new();
        private static readonly Dictionary<IntPtr, ClipboardOffer> Offers = new();
        private static readonly WndProc Procedure = Dispatch; // kept alive for the process lifetime
        private static ushort _class;

        private delegate IntPtr WndProc(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        public static IntPtr CreateMessageWindow(ClipboardOffer offer)
        {
            lock (Sync)
            {
                if (_class == 0)
                {
                    var wc = new WNDCLASSEXW
                    {
                        cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
                        lpfnWndProc = Marshal.GetFunctionPointerForDelegate(Procedure),
                        hInstance = NativeMethods.GetModuleHandleW(null),
                        lpszClassName = "WinDictatePasteOffer"
                    };
                    _class = RegisterClassExW(ref wc);
                    if (_class == 0) return IntPtr.Zero;
                }
            }
            // The window procedure looks the offer up by window handle, which only exists
            // once CreateWindowEx returns: early messages go to DefWindowProc.
            IntPtr window = CreateWindowExW(0, "WinDictatePasteOffer", null, 0, 0, 0, 0, 0, HWND_MESSAGE, IntPtr.Zero, NativeMethods.GetModuleHandleW(null), IntPtr.Zero);
            if (window != IntPtr.Zero)
                lock (Sync) Offers[window] = offer;
            return window;
        }

        public static void Forget(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            lock (Sync) Offers.Remove(window);
        }

        public static Task PendingWithdrawals()
        {
            lock (Sync)
                return Task.WhenAll(Offers.Values.Where(offer => offer._closed).Select(offer => offer._finished.Task));
        }

        private static IntPtr Dispatch(IntPtr window, uint message, IntPtr wParam, IntPtr lParam)
        {
            ClipboardOffer? offer;
            lock (Sync) Offers.TryGetValue(window, out offer);
            return offer != null ? offer.HandleMessage(window, message, wParam, lParam) : DefWindowProcW(window, message, wParam, lParam);
        }

        public static IntPtr CopyToGlobal(string text)
        {
            byte[] bytes = new byte[(text.Length + 1) * 2];
            System.Text.Encoding.Unicode.GetBytes(text, 0, text.Length, bytes, 0);
            return CopyToGlobal(bytes);
        }

        public static IntPtr CopyToGlobal(byte[] bytes)
        {
            IntPtr memory = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
            if (memory == IntPtr.Zero) return IntPtr.Zero;
            IntPtr target = GlobalLock(memory);
            if (target == IntPtr.Zero)
            {
                GlobalFree(memory);
                return IntPtr.Zero;
            }
            Marshal.Copy(bytes, 0, target, bytes.Length);
            GlobalUnlock(memory);
            return memory;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct WNDCLASSEXW
        {
            public uint cbSize;
            public uint style;
            public IntPtr lpfnWndProc;
            public int cbClsExtra;
            public int cbWndExtra;
            public IntPtr hInstance;
            public IntPtr hIcon;
            public IntPtr hCursor;
            public IntPtr hbrBackground;
            public string? lpszMenuName;
            public string lpszClassName;
            public IntPtr hIconSm;
        }

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        private static extern IntPtr CreateWindowExW(uint exStyle, string className, string? windowName, uint style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool DestroyWindow(IntPtr window);

        [DllImport("user32.dll")]
        public static extern IntPtr DefWindowProcW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool PostMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern void PostQuitMessage(int exitCode);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern nuint SetTimer(IntPtr window, nuint id, uint milliseconds, IntPtr callback);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool OpenClipboard(IntPtr owner);

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool CloseClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool EmptyClipboard();

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetClipboardData(uint format, IntPtr memory);

        [DllImport("user32.dll")]
        public static extern IntPtr GetClipboardOwner();

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        public static extern bool IsClipboardFormatAvailable(uint format);

        [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern uint RegisterClipboardFormatW(string format);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GlobalLock(IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool GlobalUnlock(IntPtr memory);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr GlobalFree(IntPtr memory);
    }
}
