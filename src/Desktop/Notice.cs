using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed class Notice : FloatingWindow
{
    private readonly DispatcherTimer timer = new();
    private readonly System.Windows.Shapes.Path glyph = new();
    private sealed class Meter : Control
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
                drawing.DrawRoundedRectangle(Foreground, null, new Rect(i * 5,(ActualHeight - height) / 2,3,height),1.5,1.5);
            }
        }
    }
    private readonly StackPanel panel = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock label = new() { VerticalAlignment = VerticalAlignment.Center,
        TextWrapping=TextWrapping.Wrap,Margin=new Thickness(5,3,7,3) };

    internal Notice(string text, InputField? field, params (string Label, Action Click)[] actions)
    {
        glyph.Style = (Style)FindResource("Symbol");
        glyph.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"FloatText");
        glyph.Data = (Geometry)FindResource(text == "已写入" ? "IconCheck" : "IconInfo");
        var symbol=new Viewbox { Child=glyph };
        symbol.SetResourceReference(WidthProperty,"FloatSymbolSize");
        symbol.SetResourceReference(HeightProperty,"FloatSymbolSize");
        panel.Children.Add(symbol);
        label.SetResourceReference(TextBlock.FontSizeProperty,"FloatFontSize");
        label.MaxWidth=FloatingTheme.Dip(Host.Options.ToolbarSize,400);
        label.Text = text;
        panel.Children.Add(label);
        for (int i = 0; i < actions.Length; ++i)
        {
            var action = actions[i];
            var b = new Button
            {
                Content = action.Label, Margin = new Thickness(2,0,0,0),
                Style = (Style)FindResource(i == 0 ? "FloatTonal" : "FloatGhost")
            };
            b.Click += (_, _) => action.Click();
            panel.Children.Add(b);
        }
        Body.Children.Add(panel);
        Anchor(field);
        timer.Tick += (_, _) => Close();
        Closing += (_, _) => timer.Stop();
    }

    public void SetText(string text) => label.Text = text;
    internal string Message => label.Text;

    internal void DismissOnClick()
    {
        // Buttons handle their own release. A drag also consumes its release.
        MouseLeftButtonUp+=(_,_)=>Close();
        var outside=new OutsideClick((HwndSource)PresentationSource.FromVisual(this),Close);
        Closing+=(_,_)=>outside.Dispose();
    }

    internal void ShowMeter(AudioTape tape)
    {
        glyph.Data = (Geometry)FindResource("IconMic");
        var clock = new TextBlock { Text="0:00", VerticalAlignment=VerticalAlignment.Center,
            Margin=new Thickness(5,0,9,0), FontFamily=new FontFamily("Consolas") };
        clock.SetResourceReference(TextBlock.FontSizeProperty,"FloatReadingSize");
        var volume = new Meter { Width=68, Height=24, VerticalAlignment=VerticalAlignment.Center, ToolTip="录音电平" };
        volume.SetResourceReference(ForegroundProperty,"FloatText");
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

}
