using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal class WorkspaceWindow : Window
{
    public static readonly DependencyProperty ToolbarProperty =
        DependencyProperty.Register(nameof(Toolbar), typeof(FrameworkElement), typeof(WorkspaceWindow));

    public FrameworkElement Toolbar
    {
        get => (FrameworkElement)GetValue(ToolbarProperty);
        set => SetValue(ToolbarProperty, value);
    }

    public WorkspaceWindow()
    {
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 34,
            ResizeBorderThickness = new Thickness(6),
            GlassFrameThickness = new Thickness(0,40,0,0),
            UseAeroCaptionButtons = true
        });
    }

    // A non-activating toolbar can leave WPF's IsActive out of sync with
    // the foreground HWND. Only the foreground editor should own shortcuts.
    internal bool IsForeground => IsVisible && new WindowInteropHelper(this).Handle==Targets.Foreground;

    internal void Present()
    {
        if (WindowState==WindowState.Minimized) WindowState=WindowState.Normal;
        if (!IsVisible) Show();
        Activate();
    }

    protected void CloseOnEscape(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape) Close();
    }

    protected void ShowMenu(object sender, RoutedEventArgs e)
    {
        var button = (Button)sender;
        var menu = button.ContextMenu;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Limit only the initial height. A maximized HWND includes an invisible sizing frame.
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
        var handle = new WindowInteropHelper(this).Handle;
        uint rounded = 2, noBorder = 0xfffffffe;
        // Leave the caption button area transparent in the template so DWM draws it.
        UpdateCaption();
        DwmSetWindowAttribute(handle, 33, in rounded, sizeof(uint));  // DWMWA_WINDOW_CORNER_PREFERENCE
        DwmSetWindowAttribute(handle, 34, in noBorder, sizeof(uint)); // DWMWA_BORDER_COLOR
    }

    internal void UpdateCaption()
    {
        var handle = new WindowInteropHelper(this).Handle;
        if (handle==0) return;
        var shell = ((SolidColorBrush)FindResource("Shell")).Color;
        uint dark = shell.R<128 ? 1u : 0u;
        uint color = (uint)(shell.R | shell.G<<8 | shell.B<<16);
        DwmSetWindowAttribute(handle, 20, in dark, sizeof(uint)); // DWMWA_USE_IMMERSIVE_DARK_MODE
        DwmSetWindowAttribute(handle, 35, in color, sizeof(uint)); // DWMWA_CAPTION_COLOR
    }

    protected override void OnStateChanged(EventArgs e)
    {
        base.OnStateChanged(e);
        FitFrame(VisualTreeHelper.GetDpi(this));
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        FitFrame(newDpi);
    }

    private void FitFrame(DpiScale scale)
    {
        // SM_CXSIZEFRAME plus SM_CXPADDEDBORDER, both returned in physical pixels.
        var dpi = (uint)Math.Round(scale.PixelsPerInchX);
        Padding = WindowState == WindowState.Maximized
            ? new Thickness((GetSystemMetricsForDpi(32,dpi) + GetSystemMetricsForDpi(92,dpi)) / scale.DpiScaleX)
            : default;
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int metric, uint dpi);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window, int attribute, in uint value, int size);
}
