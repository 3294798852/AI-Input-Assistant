using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal sealed class Notice : Window
{
    private readonly DispatcherTimer timer = new();
    private readonly StackPanel panel = new() { Orientation = Orientation.Horizontal };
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

    internal void ShowMeter(AudioTape tape)
    {
        var clock = new TextBlock { Text="0:00", Foreground=Brushes.White, VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(6,0,8,0), FontFamily=new FontFamily("Consolas") };
        var volume = new ProgressBar { Maximum=1, Width=54, Height=6, BorderThickness=new Thickness(0),
            Foreground=Brushes.Aquamarine, Background=Brushes.SlateGray, ToolTip="录音电平" };
        panel.Children.Insert(0,clock);
        panel.Children.Insert(1,volume);
        var tick = new DispatcherTimer { Interval=TimeSpan.FromMilliseconds(100) };
        int elapsed = -1;
        tick.Tick += (_,_) =>
        {
            int seconds = (int)tape.Duration.TotalSeconds;
            if (seconds != elapsed)
            {
                clock.Text = $"{seconds/60}:{seconds%60:D2}";
                elapsed = seconds;
            }
            int peak = tape.Peak;
            volume.Value = peak == 0 ? 0 : Math.Max(0,1 + 20 * Math.Log10(peak/32768d) / 54);
            if (tape.Completion.IsCompleted) tick.Stop();
        };
        Closed += (_,_) => tick.Stop();
        tick.Start();
    }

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
