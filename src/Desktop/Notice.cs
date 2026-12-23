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
    private readonly System.Windows.Shapes.Path glyph = new();
    private static readonly Brush Signal = new SolidColorBrush(Color.FromRgb(115,231,201));

    private sealed class Meter : FrameworkElement
    {
        private readonly double[] levels = new double[14];

        public void Sample(int peak)
        {
            Array.Copy(levels, 1, levels, 0, levels.Length - 1);
            levels[^1] = peak == 0 ? 0 : Math.Max(0, 1 + 20 * Math.Log10(peak / 32768d) / 54);
            InvalidateVisual();
        }

        protected override void OnRender(DrawingContext drawing)
        {
            for (int i = 0; i < levels.Length; i++)
            {
                double height = 3 + 19 * levels[i];
                drawing.DrawRoundedRectangle(Signal, null, new Rect(i * 5,(ActualHeight - height) / 2,3,height),1.5,1.5);
            }
        }
    }
    private readonly StackPanel panel = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock label = new() { Foreground = Brushes.White, VerticalAlignment = VerticalAlignment.Center,
        FontSize = 14, MaxWidth = 400, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(10,0,6,0) };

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
        Style = (Style)FindResource("Surface");
        glyph.Style = (Style)FindResource("Symbol");
        glyph.Stroke = Signal;
        glyph.Data = (Geometry)FindResource(text == "已写入" ? "IconCheck" : "IconInfo");
        panel.Children.Add(glyph);
        label.Text = text;
        panel.Children.Add(label);
        for (int i = 0; i < actions.Length; ++i)
        {
            var action = actions[i];
            var b = new Button
            {
                Content = action.Label, Focusable = false, Margin = new Thickness(6,0,0,0), MinHeight = 32,
                Style = (Style)FindResource(i == 0 ? "Tonal" : "NoticeAction")
            };
            b.Click += (_, _) => action.Click();
            panel.Children.Add(b);
        }
        Content = new Border
        {
            CornerRadius = new CornerRadius(18), Padding = new Thickness(15,9,9,9),
            Background = (Brush)FindResource("Ink"), BorderBrush = new SolidColorBrush(Color.FromRgb(59,86,81)),
            BorderThickness = new Thickness(1), Child = panel
        };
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
        glyph.Data = (Geometry)FindResource("IconMic");
        var clock = new TextBlock { Text="0:00", Foreground=Brushes.White, VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(7,0,11,0), FontFamily=new FontFamily("Consolas"), FontSize=15 };
        var volume = new Meter { Width=68, Height=24, VerticalAlignment=VerticalAlignment.Center, ToolTip="录音电平" };
        panel.Children.Insert(1,clock);
        panel.Children.Insert(2,volume);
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
            volume.Sample(tape.Peak);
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
