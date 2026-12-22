using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace InputAssistant.Desktop;

internal sealed class Notice : Window
{
    private readonly DispatcherTimer timer = new();
    private readonly TextBlock label = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        FontSize = 15, MaxWidth = 410, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(6,0,8,0) };

    internal Notice(string text, params (string Label, Action Click)[] actions)
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = new FontFamily("Microsoft YaHei UI");
        FontSize = 14;
        label.Text = text;
        var panel = new StackPanel { Orientation = Orientation.Horizontal };
        panel.Children.Add(label);
        foreach (var action in actions)
        {
            var b = new Button { Content = action.Label, Focusable = false, Margin = new Thickness(6,0,0,0) };
            b.Click += (_, _) => action.Click();
            panel.Children.Add(b);
        }
        Content = new Border { CornerRadius = new CornerRadius(13), Padding = new Thickness(12,9,12,9),
            Background = (Brush)FindResource("Ink"), Child = panel };
        SourceInitialized += (_, _) => ((HwndSource)PresentationSource.FromVisual(this)).AddHook(Watch);
        SizeChanged += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Left + (area.Width - ActualWidth) / 2;
            Top = area.Bottom - ActualHeight - 42;
        };
        timer.Tick += (_, _) => Close();
        Closed += (_, _) => timer.Stop();
    }

    public void SetText(string text) => label.Text = text;

    public void Expire(int seconds)
    {
        timer.Interval = TimeSpan.FromSeconds(seconds);
        timer.Start();
    }

    private static nint Watch(nint h, int msg, nint w, nint l, ref bool handled)
    {
        if (msg != 0x21) return 0; // WM_MOUSEACTIVATE
        handled = true;
        return 3; // MA_NOACTIVATE
    }
}
