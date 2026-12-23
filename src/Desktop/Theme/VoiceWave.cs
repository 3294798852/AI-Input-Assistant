using System.Windows;
using System.Windows.Media;

namespace InputAssistant.Desktop;

// A single vector illustration for the empty editor. The recording meter uses audio instead.
internal sealed class VoiceWave : FrameworkElement
{
    private static readonly DrawingGroup Art = Create();

    private static DrawingGroup Create()
    {
        var group = new DrawingGroup();
        var ink = new LinearGradientBrush();
        ink.StartPoint = new Point(0,0.5);
        ink.EndPoint = new Point(1,0.5);
        ink.GradientStops.Add(new(Color.FromArgb(0,76,190,255),0));
        ink.GradientStops.Add(new(Color.FromArgb(148,53,172,250),.25));
        ink.GradientStops.Add(new(Color.FromArgb(196,79,73,239),.5));
        ink.GradientStops.Add(new(Color.FromArgb(148,156,86,246),.74));
        ink.GradientStops.Add(new(Color.FromArgb(0,172,101,246),1));
        var pen = new Pen(ink,1.05);
        using (var drawing = group.Open())
        {
            for (int i = 0; i < 32; i++)
            {
                double t = i / 31d;
                var line = new StreamGeometry();
                using (var path = line.Open())
                {
                    path.BeginFigure(new(0,63),false,false);
                    path.BezierTo(new(93,63), new(107,24+76*t), new(151,53+25*t),true,true);
                    path.BezierTo(new(190,80-12*t), new(186,134-146*t), new(236,64-18*t),true,true);
                    path.BezierTo(new(283,-1+129*t), new(290,21+57*t), new(328,60+7*t),true,true);
                    path.BezierTo(new(370,101-69*t), new(398,63), new(480,63),true,true);
                }
                drawing.DrawGeometry(null,pen,line);
            }
        }
        group.Freeze();
        return group;
    }

    protected override void OnRender(DrawingContext drawingContext) => drawingContext.DrawDrawing(Art);
}
