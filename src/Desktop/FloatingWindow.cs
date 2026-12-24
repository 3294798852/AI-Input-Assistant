using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.Desktop;

// Manual placement belongs to this running editor, never to its text or caret.
internal sealed class FloatingLayout
{
    internal bool Collapsed;
    internal readonly Dictionary<string,Vector> Offsets=new();
}

internal abstract class FloatingWindow : Window
{
    protected static App Host => (App)Application.Current;
    protected readonly DockPanel Body=new() { LastChildFill=false };
    internal readonly Border Grip=new() { Background=Brushes.Transparent,Cursor=Cursors.SizeAll };
    private readonly bool toolbar;
    private InputField? field;
    private Point? pointer;
    private Point origin;
    private bool dragging;
    internal nint Handle => new WindowInteropHelper(this).Handle;
    internal Action? CancelOnDismiss { private get; init; }

    protected FloatingWindow(bool toolbar=false)
    {
        this.toolbar=toolbar;
        Style=(Style)FindResource("Surface");
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;
        Topmost=true;
        ShowActivated=false;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        SizeToContent=SizeToContent.WidthAndHeight;
        SetResourceReference(ForegroundProperty,"FloatText");
        var edge=new Border
        {
            CornerRadius=new CornerRadius(9),BorderThickness=new Thickness(1),
            Effect=new DropShadowEffect { Color=Colors.Black,BlurRadius=5,ShadowDepth=1,Opacity=.16 }
        };
        edge.SetResourceReference(Border.BackgroundProperty,"FloatSurface");
        edge.SetResourceReference(Border.BorderBrushProperty,"FloatLine");
        Body.SetResourceReference(MarginProperty,"FloatInset");
        Grip.SetResourceReference(WidthProperty,"FloatGripWidth");
        var surface=new Grid { Margin=new Thickness(3),Children={edge,Body} };
        Content=surface;
        var dots=new System.Windows.Shapes.Path { Data=(Geometry)FindResource("FloatHandle"),
            HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center };
        dots.SetResourceReference(System.Windows.Shapes.Shape.FillProperty,"FloatGrip");
        Grip.Child=dots;
        Grip.ToolTip="拖动浮条 · 双击复位";
        AutomationProperties.SetName(Grip,"拖动浮条");
        Body.Children.Add(Grip);
        EnableDrag(Grip);
        SourceInitialized+=(_,_)=>{
            if (!ShowActivated)
            {
                var source=(HwndSource)PresentationSource.FromVisual(this);
                KeepTargetFocus(source);
                // All passive prompts are transient. Buttons and drags consume their
                // own mouse release. The persistent toolbar and text editors stay open.
                if (!toolbar)
                {
                    MouseUp+=(_,_)=>Dismiss();
                    var outside=new OutsideClick(source,Dismiss);
                    Closing+=(_,_)=>outside.Dispose();
                }
            }
            // WPF first measures with a caption's minimum tracking width.
            // Once the borderless HWND exists, remeasure only if that widened it.
            if (ActualWidth>surface.DesiredSize.Width) { InvalidateMeasure(); UpdateLayout(); }
        };
        SizeChanged+=(_,_)=>Place();
    }

    // A user dismissal cancels work. Programmatic Close also ends a successful
    // step, so it must never be interpreted as cancellation.
    internal void Dismiss()
    {
        if (CancelOnDismiss is { } cancel) cancel();
        else Close();
    }

    protected void Anchor(InputField? target)
    {
        field=target;
        Grip.Visibility=target!=null && !(toolbar && Host.Floats.Collapsed) ? Visibility.Visible : Visibility.Collapsed;
    }

    protected void ResetPosition()
    {
        if (field!=null) Host.Floats.Offsets.Remove(field.Identity);
        Place();
    }

    // DragMove activates the window. Move in physical screen pixels without
    // disturbing the foreground selection, even on a scaled monitor.
    protected void EnableDrag(UIElement handle)
    {
        handle.PreviewMouseLeftButtonDown+=(_,e)=>
        {
            if (field==null) return;
            if (handle==Grip && e.ClickCount==2) { ResetPosition(); e.Handled=true; return; }
            origin=PointToScreen(new Point());
            pointer=handle.PointToScreen(e.GetPosition(handle));
            if (handle==Grip) handle.CaptureMouse();
        };
        handle.PreviewMouseMove+=(_,e)=>
        {
            if (pointer is not Point start || !handle.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed) return;
            var cursor=handle.PointToScreen(e.GetPosition(handle));
            var delta=cursor-start;
            var dpi=VisualTreeHelper.GetDpi(this);
            if (!dragging && Math.Abs(delta.X)<SystemParameters.MinimumHorizontalDragDistance*dpi.DpiScaleX &&
                Math.Abs(delta.Y)<SystemParameters.MinimumVerticalDragDistance*dpi.DpiScaleY) return;
            dragging=true;
            Place(origin+delta,cursor);
        };
        handle.PreviewMouseLeftButtonUp+=(_,e)=>
        {
            if (handle==Grip || dragging)
            {
                e.Handled=dragging;
                handle.ReleaseMouseCapture();
            }
        };
        handle.LostMouseCapture+=(_,_)=> { pointer=null; dragging=false; };
    }

    protected void Place(Point? moved=null,Point? cursor=null)
    {
        if (PresentationSource.FromVisual(this) is not HwndSource source ||
            ActualWidth<=0 || ActualHeight<=0 || (dragging && moved==null)) return;
        var dpi=VisualTreeHelper.GetDpi(this);
        int width=(int)Math.Round(ActualWidth*dpi.DpiScaleX),height=(int)Math.Round(ActualHeight*dpi.DpiScaleY);
        var bounds=field?.Bounds ?? Rect.Empty;
        var anchor=bounds.IsEmpty ? new Point() : bounds.TopRight;
        var rect=field?.Caret ?? Rect.Empty;
        if (rect.IsEmpty || toolbar && field?.Access==Core.Access.Caret) rect=bounds;
        Point? manual=moved;
        if (manual==null && field!=null && Host.Floats.Offsets.TryGetValue(field.Identity,out var offset))
            manual=anchor+offset-new Vector(width,height);
        var at=cursor ?? (manual+new Vector(width/2d,height/2d)) ?? (rect.IsEmpty ? null : rect.TopLeft);
        var screen=at is Point point ? Forms.Screen.FromPoint(new System.Drawing.Point((int)point.X,(int)point.Y)) :
            Forms.Screen.FromHandle(field?.Top ?? Targets.Foreground);
        var work=screen.WorkingArea;
        int x=work.Left+(work.Width-width)/2,y=work.Bottom-height-36;
        if (manual is Point pos) { x=(int)Math.Round(pos.X); y=(int)Math.Round(pos.Y); }
        else if (!rect.IsEmpty)
        {
            x=(int)(toolbar ? rect.Right-width : rect.Left-16);
            y=(int)rect.Top-height;
            if (y<work.Top) y=rect.Height>work.Height/2 ? (int)rect.Top+4 : (int)rect.Bottom;
        }
        x=Math.Clamp(x,work.Left,Math.Max(work.Left,work.Right-width));
        y=Math.Clamp(y,work.Top,Math.Max(work.Top,work.Bottom-height));
        if (moved!=null && field!=null)
            Host.Floats.Offsets[field.Identity]=new Point(x+width,y+height)-anchor;
        SetWindowPos(source.Handle,0,x,y,0,0,0x15);
    }

    private static void KeepTargetFocus(HwndSource source)
    {
        // WM_MOUSEACTIVATE alone still allows WPF mouse capture to momentarily
        // clear the foreground editor's keyboard focus when the button closes.
        const int extendedStyle=-20, noActivate=0x08000000;
        SetWindowLongW(source.Handle,extendedStyle,GetWindowLongW(source.Handle,extendedStyle)|noActivate);
        source.AddHook(NoActivate);
    }

    private static nint NoActivate(nint h,int msg,nint w,nint l,ref bool handled)
    {
        if (msg!=0x21) return 0;
        handled=true;
        return 3;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint h,int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint h,int index,int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
}
