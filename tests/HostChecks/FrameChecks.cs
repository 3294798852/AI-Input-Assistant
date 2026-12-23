using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    [StructLayout(LayoutKind.Sequential)]
    private struct FrameRect { public int Left, Top, Right, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint handle, out FrameRect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint handle, nint device, uint flags);
    [DllImport("user32.dll")] private static extern nint SendMessageW(nint handle, uint message, nint argument, nint point);

    private static async Task CheckMaximize(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(hwnd, out var before)) throw new InvalidOperationException("Missing draft frame");
        SystemCommands.MaximizeWindow(window);
        await Until(() => window.WindowState == WindowState.Maximized);
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        var area = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        var frame = (FrameworkElement)window.Template.FindName("Frame",window);
        var start = frame.PointToScreen(new System.Windows.Point(0,0));
        var end = frame.PointToScreen(new System.Windows.Point(frame.ActualWidth,frame.ActualHeight));
        SystemCommands.RestoreWindow(window);
        await Until(() => window.WindowState == WindowState.Normal);
        Check(Math.Abs(start.X-area.Left) <= 1 && Math.Abs(start.Y-area.Top) <= 1 &&
              Math.Abs(end.X-area.Right) <= 1 && Math.Abs(end.Y-area.Bottom) <= 1,
              $"maximized content {start} - {end} fits {area}");
        Check(GetWindowRect(hwnd, out var after) && before.Right-before.Left == after.Right-after.Left &&
              before.Bottom-before.Top == after.Bottom-after.Top, "maximize and restore draft size");
    }

    // Print only the synthetic window owned by this STA. Includes the non-client frame.
    private static async Task CaptureWindow(Window window, string name)
    {
        window.UpdateLayout();
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        var handle = new WindowInteropHelper(window).Handle;
        if (!GetWindowRect(handle, out var rect)) throw new InvalidOperationException("No visible frame");
        int width = rect.Right - rect.Left, height = rect.Bottom - rect.Top;
        double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
        int Hit(double x, double y)
        {
            int px = rect.Left + (int)Math.Round(x * scale), py = rect.Top + (int)Math.Round(y * scale);
            return (int)SendMessageW(handle, 0x84, 0, (py << 16) | (px & 0xffff));
        }
        double w = width / scale;
        using var bitmap = new System.Drawing.Bitmap(width,height);
        // A newly created off-screen HWND can have a caption but no WPF surface yet.
        // Wait for the shell below the DWM strip in either window theme.
        var shell = ((SolidColorBrush)window.FindResource("Shell")).Color;
        var elapsed = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            DwmFlush();
            using (var graphics = System.Drawing.Graphics.FromImage(bitmap))
            {
                nint dc = graphics.GetHdc();
                try
                {
                    if (!PrintWindow(handle, dc, 2)) throw new InvalidOperationException("Frame capture failed");
                }
                finally { graphics.ReleaseHdc(dc); }
            }
            if (Math.Abs(bitmap.GetPixel(9,(int)(64*scale)).R-shell.R)<=2) break;
            if (elapsed.ElapsedMilliseconds > 2000) throw new TimeoutException(name + " WPF surface did not render");
            await Task.Delay(40);
        }
        System.IO.Directory.CreateDirectory("tmp/dev/views");
        bitmap.Save($"tmp/dev/views/{name}-frame.png",System.Drawing.Imaging.ImageFormat.Png);
        Check(Hit(w-23,16) == 20 && Hit(w-69,16) == 9 && Hit(w-115,16) == 8 &&
              Hit(1,120) == 10 && Hit(108,20) == 2, name + " drag, resize and native caption buttons");
        SendMessageW(handle, 0x02A2, 0, 0); // WM_NCMOUSELEAVE clears the DWM hover between views.
        if (window is Desktop.DraftWindow draft)
        {
            var point = draft.Book.TranslatePoint(new System.Windows.Point(draft.Book.ActualWidth/2, draft.Book.ActualHeight/2), window);
            Check(Hit(point.X,point.Y) == 1, "title bar actions receive clicks");
        }
    }
}
