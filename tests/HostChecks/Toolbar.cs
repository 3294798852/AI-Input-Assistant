using System.Windows;
using MenuItem=System.Windows.Controls.MenuItem;
using Color=System.Windows.Media.Color;
using System.Windows.Media;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;
using Point=System.Windows.Point;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task CheckToolbar(App app,Services services,Forms.TextBox edit,bool views)
    {
        var ui=app.Controller;
        var selection=edit.SelectedText;
        await BarReady(app,"快捷输入");
        var bar=ui.Bar!;
        bool SameField()=>edit.Focused && edit.SelectedText==selection && ui.Bar==bar;
        Color Surface()=>((SolidColorBrush)bar.FindResource("FloatSurface")).Color;
        async Task Choose(string label)
        {
            var menu=bar.ContextMenu!;
            await ClickToolbarElement(app,bar.Grip,right:true);
            await Until(()=>menu.IsOpen && menu.ActualHeight>0,()=>Describe(app));
            var option=menu.Items.OfType<MenuItem>().Single(i=>Equals(i.Header,label));
            Check(SameField() && menu.Items.OfType<MenuItem>().Count(i=>i.IsChecked)==1,"menu retains selection and shows active theme");
            if (views && label=="浅色") CaptureVisual(menu,"toolbar-menu");
            await ClickToolbarElement(app,option);
            await Until(()=>!menu.IsOpen);
        }
        var automatic=Surface();
        Check(bar.ActualHeight<42 && bar.ActualWidth<245,$"expanded size {bar.ActualWidth:F1} x {bar.ActualHeight:F1} DIP");
        foreach (var choice in new[] { BarTheme.Dark,BarTheme.Light })
        {
            if (choice==BarTheme.Light) await Choose("浅色");
            else await app.SetToolbar(theme:choice);
            await Until(()=>services.Options.ToolbarTheme==choice);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            Check(SameField() && (Surface().R<128)==(choice==BarTheme.Dark),"theme changes in place "+choice);
            if (views) Capture(bar,choice==BarTheme.Dark ? "toolbar-dark" : "toolbar-light");
        }
        await app.SetToolbar(theme:BarTheme.System);
        Check(Surface()==automatic,"return to Windows app color");
        Point RightEdge()=>bar.PointToScreen(new Point(bar.ActualWidth,bar.ActualHeight));
        var home=RightEdge();
        async Task Drag(FrameworkElement handle,int dx,int dy)
        {
            var p=handle.PointToScreen(new Point(handle.ActualWidth/2,handle.ActualHeight/2));
            var at=new System.Drawing.Point((int)p.X,(int)p.Y);
            var saved=Forms.Cursor.Position;
            Check(app.Isolated && ui.TestHost?.Invoke(Targets.Foreground)==true &&
                bar.Handle!=0 && WindowFromPoint(at)==bar.Handle,"drag on controlled toolbar only");
            try
            {
                Forms.Cursor.Position=at;
                await Until(()=>handle.IsMouseOver);
                Check(Forms.Cursor.Position==at && WindowFromPoint(at)==bar.Handle,"drag handle hit");
                mouse_event(2,0,0,0,0);
                try
                {
                    await Until(()=>handle.IsMouseCaptured);
                    at.Offset(dx,dy);
                    Forms.Cursor.Position=at;
                    await Task.Delay(80);
                }
                finally { mouse_event(4,0,0,0,0); }
                await Until(()=>!handle.IsMouseCaptured);
            }
            finally { if (Forms.Cursor.Position==at) Forms.Cursor.Position=saved; }
        }

        await Drag(bar.Grip,74,43);
        ui.Refresh();
        await Task.Delay(100);
        Check(SameField() && (RightEdge()-home-new Vector(74,43)).Length<3,"drag survives field refresh");
        var placed=RightEdge();
        await PressToolbar(app,"收起浮条");
        await Until(()=>bar.ActualWidth<42);
        Check(SameField() && (RightEdge()-placed).Length<3,"minimize at the same edge without activation");
        if (views) { await Task.Delay(70); Capture(bar,"toolbar-mini"); }
        await Drag(BarAction(bar,"展开浮条"),-42,-65);
        Check(SameField() && bar.ActualWidth<42 && (RightEdge()-placed-new Vector(-42,-65)).Length<3,
            "dragging the small button does not expand it");
        await PressToolbar(app,"展开浮条");
        await Until(()=>bar.ActualWidth>100);
        Check(SameField(),"expand without changing selection");
        var work=Forms.Screen.FromHandle(bar.Handle).WorkingArea;
        var grip=bar.Grip.PointToScreen(new Point(bar.Grip.ActualWidth/2,bar.Grip.ActualHeight/2));
        await Drag(bar.Grip,work.Right-2-(int)grip.X,work.Bottom-2-(int)grip.Y);
        var corner=new Point(work.Right,work.Bottom);
        Check((RightEdge()-corner).Length<3,"keep the whole toolbar in the work area");
        int start=edit.SelectionStart;
        edit.Select(start,0);
        ui.Refresh();
        await Until(()=>ui.Location?.Access==Access.Caret);
        Check(ui.Bar==bar && (RightEdge()-corner).Length<3 &&
            BarAction(bar,"听写").Background==bar.FindResource("FloatSelected"),"caret keeps placement and highlights dictation");
        edit.Select(start,selection.Length);
        ui.Refresh();
        await Until(()=>ui.Location?.Access==Access.Selection);
        Check(SameField() && (RightEdge()-corner).Length<3 &&
            BarAction(bar,"改写").Background==bar.FindResource("FloatSelected"),"selection keeps placement and highlights rewrite");
        await Choose("恢复默认位置");
        Check((RightEdge()-home).Length<3,"restore automatic placement");
        await Choose("隐藏浮条");
        await Until(()=>ui.Bar==null);
        Check(!app.ShowToolbarItem.Checked,"tray reflects hidden toolbar");
        app.ShowToolbarItem.PerformClick();
        await BarReady(app,"快捷输入");
        Check(app.ShowToolbarItem.Checked && edit.Focused && edit.SelectedText==selection,"restore from tray");
        var request=await StartEdit(app,true);
        if (views) Capture(request,"requirement");
        Click(BarAction(request,"×"));
        await Until(()=>!ui.Busy && edit.Focused);
        Check(edit.SelectedText==selection,"close request and preserve selection");
    }
}
