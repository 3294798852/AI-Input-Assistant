using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using InputAssistant.Windows;
using Forms = System.Windows.Forms;

namespace InputAssistant.Desktop;

internal sealed class InputBar : Window
{
    internal StackPanel Rows { get; } = new();
    internal string Mode { get; }
    internal TextBox? Editor { get; private set; }
    internal nint Handle => new WindowInteropHelper(this).Handle;
    internal bool Composing { get; private set; }
    private InputField? anchor;

    internal InputBar(string mode)
    {
        Mode=mode;
        Title=mode+" · 输入助手";
        Style=(Style)FindResource("Surface");
        WindowStyle=WindowStyle.None;
        ResizeMode=ResizeMode.NoResize;
        ShowInTaskbar=false;
        Topmost=true;
        ShowActivated=false;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        SizeToContent=SizeToContent.WidthAndHeight;
        Content=new Border
        {
            Margin=new Thickness(10), Background=Brushes.White, BorderBrush=Brush("Edge"),
            BorderThickness=new Thickness(1), CornerRadius=new CornerRadius(15),
            Effect=new DropShadowEffect { Color=Color.FromRgb(32,39,70),BlurRadius=14,ShadowDepth=2,Opacity=.18 },
            Padding=new Thickness(6), Child=Rows
        };
        SourceInitialized+=(_,_)=>{
            var source=(HwndSource)PresentationSource.FromVisual(this);
            if (Editor==null) KeepTargetFocus(source);
            else source.AddHook(Composition);
        };
        SizeChanged+=(_,_)=>Place(this,anchor,mode=="快捷输入");
    }

    internal Brush Brush(string name) => (Brush)FindResource(name);

    internal StackPanel Row()
    {
        var row=new StackPanel { Orientation=Orientation.Horizontal };
        Rows.Children.Add(row);
        return row;
    }

    internal void Paragraph(string content,bool emphasis=false)
    {
        var label=new TextBlock
        {
            Text=content,TextWrapping=TextWrapping.Wrap,FontSize=16,
            Foreground=Brush(emphasis ? "Accent":"Ink"),
            FontWeight=emphasis ? FontWeights.SemiBold : FontWeights.Normal,
            Margin=new Thickness(12,6,12,10)
        };
        Rows.Children.Add(new ScrollViewer { Content=label,MaxHeight=emphasis ? 105 : 195,
            MaxWidth=480,VerticalScrollBarVisibility=ScrollBarVisibility.Auto });
    }

    internal Button Action(Panel parent,string text,string icon,Action click,string style="Ghost",string? tip=null)
    {
        var button=new Button
        {
            Content=text, Style=(Style)FindResource(style), ToolTip=tip,
            FontSize=15, Padding=new Thickness(11,5,11,5), MinHeight=34, Margin=new Thickness(1,0,1,0),
            Focusable=false
        };
        if (icon.Length>0) Ui.SetIcon(button,(Geometry)FindResource(icon));
        button.Click+=(_,_)=>click();
        parent.Children.Add(button);
        return button;
    }

    internal TextBox Input(Panel parent,string hint,Action submit,Action cancel)
    {
        var box=new TextBox { Width=312,FontSize=16,Margin=new Thickness(2,0,6,0),VerticalContentAlignment=VerticalAlignment.Center };
        Ui.SetHint(box,hint);
        AutomationProperties.SetName(box,hint);
        Editor=box;
        parent.Children.Add(box);
        bool enter=false;
        TextCompositionManager.AddPreviewTextInputStartHandler(box,(_,_)=>Composing=true);
        TextCompositionManager.AddPreviewTextInputHandler(box,(_,_)=>Composing=false);
        box.PreviewKeyDown+=(_,e)=>
        {
            if (Composing || e.Key==Key.ImeProcessed) return;
            if (e.Key==Key.Escape) { e.Handled=true; cancel(); }
            if (e.Key==Key.Enter) { e.Handled=true; enter=true; }
        };
        box.PreviewKeyUp+=(_,e)=>
        {
            if (!enter || e.Key!=Key.Enter) return;
            e.Handled=true;
            enter=false;
            if (!Composing) submit();
        };
        return box;
    }

    internal void Reveal(InputField? field)
    {
        anchor=field;
        if (!IsVisible)
        {
            ShowActivated=Editor!=null;
            Show();
            if (Editor!=null) { Activate(); Keyboard.Focus(Editor); }
        }
        Place(this,field,Mode=="快捷输入");
    }

    // Use physical monitor coordinates for the position and WPF units for layout.
    internal static void Place(Window window,InputField? field,bool toolbar=false)
    {
        if (PresentationSource.FromVisual(window) is not HwndSource source ||
            window.ActualWidth<=0 || window.ActualHeight<=0) return;
        var rect=field?.Caret ?? Rect.Empty;
        if (rect.IsEmpty || toolbar && field?.Access==Core.Access.Caret) rect=field?.Bounds ?? Rect.Empty;
        var screen=rect.IsEmpty ? Forms.Screen.FromHandle(field?.Top ?? Targets.Foreground) :
            Forms.Screen.FromPoint(new System.Drawing.Point((int)rect.Left,(int)rect.Top));
        var work=screen.WorkingArea;
        var dpi=VisualTreeHelper.GetDpi(window);
        int width=(int)Math.Ceiling(window.ActualWidth*dpi.DpiScaleX), height=(int)Math.Ceiling(window.ActualHeight*dpi.DpiScaleY);
        int x=work.Left+(work.Width-width)/2, y=work.Bottom-height-36;
        if (!rect.IsEmpty)
        {
            x=(int)(toolbar ? rect.Right-width : rect.Left-16);
            y=(int)rect.Top-height;
            if (y<work.Top) y=rect.Height>work.Height/2 ? (int)rect.Top+4 : (int)rect.Bottom;
        }
        SetWindowPos(source.Handle,0,Math.Clamp(x,work.Left,Math.Max(work.Left,work.Right-width)),
            Math.Clamp(y,work.Top,Math.Max(work.Top,work.Bottom-height)),0,0,0x15);
    }

    internal static void KeepTargetFocus(HwndSource source)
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

    private nint Composition(nint h,int msg,nint w,nint l,ref bool handled)
    {
        if (msg==0x10d) Composing=true;
        if (msg==0x10e) Composing=false;
        return 0;
    }

    [DllImport("user32.dll")] private static extern int GetWindowLongW(nint h,int index);
    [DllImport("user32.dll")] private static extern int SetWindowLongW(nint h,int index,int value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint h,nint after,int x,int y,int w,int height,uint flags);
}
