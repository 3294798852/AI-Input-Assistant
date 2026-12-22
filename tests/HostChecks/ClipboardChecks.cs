using System.Runtime.InteropServices;
using InputAssistant.Windows;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    // A separate non-interactive window station has its own clipboard. This probe
    // runs in a dedicated process before WPF/WinForms creates any windows.
    private static int CheckClipboard()
    {
        nint initial = GetProcessWindowStation();
        // Clipboard, desktop creation, global atoms and station attributes only.
        nint station = CreateWindowStationW("InputAssistant_" + Guid.NewGuid().ToString("N"), 0, 0x3F, 0);
        if (station == 0 || station == initial || !SetProcessWindowStation(station))
        {
            Console.WriteLine($"Station created={station!=0}, error={Marshal.GetLastWin32Error()}");
            return 5;
        }
        nint desktop = CreateDesktopW("Test", 0, 0, 0, 0x83, 0);
        if (desktop == 0 || !SetThreadDesktop(desktop) || GetProcessWindowStation() != station)
        {
            Console.WriteLine($"Desktop created={desktop!=0}, error={Marshal.GetLastWin32Error()}");
            return 6;
        }

        using var lease = new ClipboardLease();
        Check(lease.Begin("项目\r\n一二"), "W05 empty clipboard");
        Check(Read() == "项目\r\n一二" && lease.End() && Read() == "", "W05 delivered and cleared");
        Write("先前内容");
        Check(lease.Begin("甲\r\n乙") && Read() == "甲\r\n乙" && lease.End() && Read() == "先前内容",
              "W05 original text restored");
        Check(lease.Begin("临时"), "W05 acquire");
        Write("更新");
        Check(!lease.StillOwned() && lease.End() && Read() == "更新", "W05 keep newer copy");
        System.Windows.Forms.Clipboard.SetData(System.Windows.Forms.DataFormats.Rtf, @"{\rtf1 sample}");
        Check(!lease.Begin("临时") && System.Windows.Forms.Clipboard.ContainsData(System.Windows.Forms.DataFormats.Rtf),
              "W05 leave rich formats unchanged");
        return 0;
    }

    private static void Write(string value)
    {
        if (!OpenClipboard(GetDesktopWindow())) throw new InvalidOperationException();
        try
        {
            EmptyClipboard();
            nint data = Marshal.StringToHGlobalUni(value);
            if (SetClipboardData(13, data) == 0) throw new InvalidOperationException();
        }
        finally { CloseClipboard(); }
    }

    private static string Read()
    {
        if (!OpenClipboard(0)) throw new InvalidOperationException();
        try
        {
            nint data = GetClipboardData(13);
            if (data == 0) return "";
            try { return Marshal.PtrToStringUni(GlobalLock(data))!; }
            finally { GlobalUnlock(data); }
        }
        finally { CloseClipboard(); }
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern nint CreateWindowStationW(string name, int flags, int access, nint sa);
    [DllImport("user32.dll")] private static extern nint GetProcessWindowStation();
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetProcessWindowStation(nint station);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern nint CreateDesktopW(string name, nint device, nint mode, int flags, int access, nint sa);
    [DllImport("user32.dll", SetLastError = true)] private static extern bool SetThreadDesktop(nint desktop);
    [DllImport("user32.dll")] private static extern nint GetDesktopWindow();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(nint owner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern nint SetClipboardData(int fmt, nint data);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(int fmt);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint mem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(nint mem);
}
