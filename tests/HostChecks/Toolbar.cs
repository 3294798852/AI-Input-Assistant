using System.Windows;
using System.Windows.Automation;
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
        string Detail()=>$"focus {edit.Focused}, selection {edit.SelectionStart}+{edit.SelectionLength} of {selection.Length}, original bar {ui.Bar==bar}, {Describe(app)}";
        bool SameField()=>edit.Focused && edit.SelectedText==selection && ui.Bar==bar;
        Color Surface()=>((SolidColorBrush)bar.FindResource("FloatSurface")).Color;
        async Task<ToolbarMenu> OpenMenu(FrameworkElement handle)
        {
            await ClickToolbarElement(app,handle,right:true);
            await Until(()=>bar.Menu is {IsOpen:true, Child.RenderSize.Height:>0},()=>Describe(app));
            Check(SameField(),"menu retains selection");
            return bar.Menu!;
        }
        async Task Choose(string label)
        {
            var menu=await OpenMenu(bar.Grip);
            var option=BarAction(menu.Child,label);
            if (views && label=="浅色") CaptureVisual((FrameworkElement)menu.Child,"toolbar-menu");
            await ClickToolbarElement(app,option);
            await Until(()=>!menu.IsOpen);
        }
        var automatic=Surface();
        Check(bar.ActualHeight<42 && bar.ActualWidth-BarAction(bar,"翻译").ActualWidth<245,
            $"expanded size {bar.ActualWidth:F1} x {bar.ActualHeight:F1} DIP");
        foreach (var choice in new[] { BarTheme.Dark,BarTheme.Light })
        {
            if (choice==BarTheme.Light) await Choose("浅色");
            else await app.SetToolbar(theme:choice);
            await Until(()=>services.Options.ToolbarTheme==choice);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            Check(SameField() && (Surface().R<128)==(choice==BarTheme.Dark),
                $"theme changes in place {choice}, {Surface()}, {Detail()}");
            if (views) Capture(bar,choice==BarTheme.Dark ? "toolbar-dark" : "toolbar-light");
        }
        await app.SetToolbar(theme:BarTheme.System);
        Check(Surface()==automatic,"return to Windows app color");
        var dismiss=await OpenMenu(bar.Grip);
        await ClickToolbarElement(app,BarAction(bar,"改写"));
        Check(!dismiss.IsOpen && SameField() && !ui.Busy,"clicking an action only dismisses the open menu");
        foreach (bool icons in new[] {false,true})
        {
            if (icons) { await Choose("极简"); await Until(()=>services.Options.ToolbarIconsOnly); }
            double width=0,height=0,fontSize=0,iconSize=0;
            foreach (var size in Desktop.Appearance.Sizes)
            {
                if (size.Value==BarSize.Medium && !icons) await Choose(size.Label);
                else await app.SetToolbar(size:size.Value);
                await Until(()=>services.Options.ToolbarSize==size.Value);
                bar.UpdateLayout();
                Check(SameField() && bar.ActualWidth>width && bar.ActualHeight>height &&
                    (bar.ActualWidth/bar.ActualHeight<5)==icons,$"toolbar {icons} / {size.Value}: {bar.RenderSize}");
                width=bar.ActualWidth;
                height=bar.ActualHeight;
                var first=BarAction(bar,"听写");
                var glyph=(FrameworkElement)first.Template.FindName("Icon",first);
                Check(first.FontSize>fontSize && glyph.Width>iconSize &&
                    ((FrameworkElement)bar.Content).LayoutTransform.Value.IsIdentity,
                    $"native text and icon sizes {first.FontSize} / {glyph.Width} DIP");
                fontSize=first.FontSize;
                iconSize=glyph.Width;
                double previousX=-1;
                foreach (var name in new[] {"听写","改写","翻译","常用语"})
                {
                    var action=BarAction(bar,name);
                    var x=action.TranslatePoint(new Point(),bar).X;
                    var label=(FrameworkElement)action.Template.FindName("Label",action);
                    Check(x>previousX && action.IsVisible && label.IsVisible!=icons && AutomationProperties.GetName(action)==name &&
                        action.ToolTip.ToString()!.Contains(name),"action stays discoverable: "+name);
                    previousX=x;
                }
                if (views) Capture(bar,(icons ? "icons-" : "regular-")+size.Value);
            }
        }
        await Choose("普通");
        await Until(()=>!services.Options.ToolbarIconsOnly);
        await app.SetToolbar(size:BarSize.Small);
        bar.UpdateLayout();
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
        using var outside=new Forms.Button();
        edit.FindForm()!.Controls.Add(outside);
        var miniMenu=await OpenMenu(BarAction(bar,"展开浮条"));
        Check(outside.Focus(),"focus controlled non-editor");
        await Until(()=>ui.Location==null && ui.Bar==null && !miniMenu.IsOpen,()=>Describe(app));
        Check(edit.Focus(),"refocus controlled editor");
        await Until(()=>ui.Bar is {IsVisible:true,Mode:"快捷输入"},()=>
            $"{Describe(app)} expected form/edit {edit.FindForm()?.Handle:X}/{edit.Handle:X}, focus {Targets.Focused()}");
        bar=ui.Bar!;
        Check(SameField() && Math.Abs(bar.ActualWidth-bar.ActualHeight)<1 &&
            (RightEdge()-placed).Length<3,"recreated compact toolbar fits its button and retains placement");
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
        var prefs=services.Options;
        await services.Settings.Save(prefs,prefs with {Editor=null});
        await CheckSetupPrompts(app,edit,outside);
    }

    private static async Task CheckSetupPrompts(App app,Forms.TextBox edit,Forms.Button outside)
    {
        await app.SetToolbar(size:BarSize.Large,iconsOnly:true);
        async Task<Notice> Prompt(string action)
        {
            await BarReady(app,"快捷输入");
            // A selection moves the toolbar from the field edge to the text.
            var expected=edit.SelectionLength==0 ? Access.Caret : Access.Selection;
            await Until(()=>app.Controller.Location?.Access==expected,()=>Describe(app));
            await PressToolbar(app,action);
            await Until(()=>app.HasNotice,()=>Describe(app));
            return app.Windows.OfType<Notice>().Single();
        }
        var prompt=await Prompt("改写");
        Check(prompt.ActualHeight>42,"large icons open a correspondingly scaled, labelled setup prompt");
        await ClickToolbarElement(app,prompt);
        await BarReady(app,"快捷输入");
        Check(!app.HasNotice && edit.Focused,"clicking the model prompt body returns to the editor");
        await Prompt("改写");
        outside.Focus();
        await Until(()=>!app.HasNotice && app.Controller.Bar==null);
        edit.Focus();
        edit.Select(edit.TextLength,0);
        var missing=await Prompt("改写");
        Check(missing.Message=="请先选中要改的文字。","an empty selection takes precedence over model setup");
        await ClickToolbarElement(app,missing);
        Check(!missing.IsVisible && !app.HasNotice,"selection reminder closes on the click itself");
        await BarReady(app,"快捷输入");
        Check(edit.Focused && edit.SelectionStart==edit.TextLength,
            "dismiss the selection reminder without moving the caret");
        var empty=await Prompt("翻译");
        Check(empty.Message=="请先选中要翻译的文字。","empty translation requires a selection");
        await ClickToolbarElement(app,empty);
        await BarReady(app,"快捷输入");
        edit.SelectAll();
        SettingsWindow? previous=null;
        foreach (var (action,tab) in new[] {("改写",0),("翻译",2),("听写",1)})
        {
            if (tab==1) edit.Select(edit.TextLength,0);
            var notice=await Prompt(action);
            await ClickToolbarElement(app,BarAction(notice,"设置"));
            await Until(()=>app.Windows.OfType<SettingsWindow>().Any(w=>w.IsForeground && w.WindowState!=WindowState.Minimized));
            var settings=app.Windows.OfType<SettingsWindow>().Single();
            Check(settings.Tabs.SelectedIndex==tab && !app.HasNotice && settings.ShowInTaskbar &&
                !System.Windows.Interop.ComponentDispatcher.IsThreadModal,"foreground model settings: "+action);
            if (tab==0)
            {
                previous=settings;
                settings.EditorPane.TitleBox.Text="测试中未保存";
            }
            else
            {
                Check(previous==settings && settings.EditorPane.TitleBox.Text=="测试中未保存",
                    "background settings allow toolbar input and restore in place without resetting edits");
            }
            if (tab==1) settings.Close();
            else settings.WindowState=WindowState.Minimized;
            edit.FindForm()!.Activate();
            edit.Focus();
        }
    }
}
