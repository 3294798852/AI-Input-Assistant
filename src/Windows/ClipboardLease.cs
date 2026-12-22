using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Interop;
using System.Windows.Threading;
using Windows.Win32;

namespace InputAssistant.Windows;

// Clipboard ownership and WM_RENDERFORMAT must live on a thread that can answer
// a synchronous request from the editor while the UIA thread checks the target.
internal sealed class ClipboardLease : IDisposable
{
    private const uint Unicode = 13;
    private readonly TaskCompletionSource<HwndSource> ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly List<(uint Format, byte[] Bytes)> original = [];
    private byte[]? pending;
    private uint sequence;
    private bool owned;

    public ClipboardLease()
    {
        var thread = new Thread(() =>
        {
            try
            {
                using var window = new HwndSource(new HwndSourceParameters("InputAssistant.Clipboard")
                { ParentWindow = (nint)(-3), WindowStyle = 0, Width = 0, Height = 0 });
                window.AddHook(Render);
                ready.SetResult(window);
                Dispatcher.Run();
            }
            catch (Exception e) { ready.TrySetException(e); }
        }) { IsBackground = true, Name = "InputAssistant.Clipboard" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public bool Begin(string text)
    {
        var win = ready.Task.GetAwaiter().GetResult();
        return win.Dispatcher.Invoke(() =>
        {
            if (owned || !OpenClipboard(win.Handle)) return false;
            try
            {
                original.Clear();
                List<uint> formats = [];
                for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f))
                {
                    // CF_TEXT / OEMTEXT / UNICODETEXT / LOCALE are movable global memory.
                    if (f is not (1 or 7 or 13 or 16)) return false;
                    formats.Add(f);
                }
                if (Marshal.GetLastWin32Error() != 0) return false;
                // Never materialize text from a mixed clipboard we cannot restore.
                foreach (uint f in formats)
                {
                    nint data = GetClipboardData(f);
                    nuint size = GlobalSize(data);
                    if (size == 0 || size > (nuint)Array.MaxLength) return false;
                    var copy = new byte[(int)size];
                    nint ptr = GlobalLock(data);
                    if (ptr == 0) return false;
                    try { Marshal.Copy(ptr, copy, 0, copy.Length); }
                    finally { GlobalUnlock(data); }
                    original.Add((f, copy));
                }
                pending = Encoding.Unicode.GetBytes(text + '\0');
                if (!EmptyClipboard()) return false;
                owned = true;
                foreach (string flag in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
                {
                    uint f = RegisterClipboardFormatW(flag);
                    if (f == 0 || !Place(f, new byte[4])) { Restore(); return false; }
                }
                SetClipboardData(Unicode, 0);
                if (!IsClipboardFormatAvailable(Unicode)) { Restore(); return false; }
                return true;
            }
            finally
            {
                CloseClipboard();
                if (owned) sequence = PInvoke.GetClipboardSequenceNumber();
                else { pending = null; original.Clear(); }
            }
        });
    }

    private nint Render(nint hwnd, int message, nint w, nint l, ref bool handled)
    {
        if (message == 0x305 && (uint)w == Unicode && pending != null)
        {
            handled = true;
            if (Place(Unicode, pending)) pending = null;
            sequence = PInvoke.GetClipboardSequenceNumber();
        }
        return 0;
    }

    public bool StillOwned()
    {
        var win = ready.Task.Result;
        return win.Dispatcher.Invoke(() => owned && (nint)PInvoke.GetClipboardOwner() == win.Handle &&
            sequence == PInvoke.GetClipboardSequenceNumber());
    }

    public bool End()
    {
        var win = ready.Task.Result;
        for (int i = 0; i < 10; i++)
        {
            bool? result = win.Dispatcher.Invoke<bool?>(() =>
            {
                if (!owned) return true;
                if (!OpenClipboard(win.Handle)) return null;
                try
                {
                    if ((nint)PInvoke.GetClipboardOwner() != win.Handle ||
                        sequence != PInvoke.GetClipboardSequenceNumber())
                    {
                        owned = false;
                        pending = null;
                        original.Clear();
                        return true; // Someone else supplied newer content.
                    }
                    return Restore();
                }
                finally { CloseClipboard(); }
            });
            if (result.HasValue) return result.Value;
            Thread.Sleep(20);
        }
        return false;
    }

    private bool Restore()
    {
        if (!EmptyClipboard()) return false;
        bool restored = true;
        foreach (var entry in original) restored &= Place(entry.Format, entry.Bytes);
        owned = false;
        original.Clear();
        pending = null;
        return restored;
    }

    private static bool Place(uint format, byte[] bytes)
    {
        nint memory = GlobalAlloc(2, (nuint)bytes.Length);
        if (memory == 0) return false;
        nint ptr = GlobalLock(memory);
        if (ptr != 0)
        {
            Marshal.Copy(bytes, 0, ptr, bytes.Length);
            GlobalUnlock(memory);
            if (SetClipboardData(format, memory) != 0) return true; // Ownership transfers to Windows.
        }
        GlobalFree(memory);
        return false;
    }

    public void Dispose()
    {
        End();
        ready.Task.Result.Dispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
    }

    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint hwnd);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll", SetLastError = true)] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint data);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterClipboardFormatW(string name);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint data);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint data);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint data);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint bytes);
    [DllImport("kernel32.dll")] private static extern nint GlobalFree(nint data);
}
