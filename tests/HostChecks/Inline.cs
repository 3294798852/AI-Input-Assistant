using Button=System.Windows.Controls.Button;
using System.Windows.Media;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static Button BarAction(System.Windows.Window bar,string text)
    {
        static IEnumerable<Button> Find(System.Windows.DependencyObject obj)
        {
            if (obj is Button button) yield return button;
            else for (int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach (var found in Find(VisualTreeHelper.GetChild(obj,i))) yield return found;
        }
        return Find(bar).First(b=>b.Content is string value && value.Contains(text,StringComparison.Ordinal));
    }

    private static Task BarReady(App app,string mode) =>
        Until(()=>app.Controller.Bar is {IsVisible:true} bar && bar.Mode==mode,
            ()=>$"expected {mode}, bar {app.Controller.Bar?.Mode}, access {app.Controller.Location?.Access}, "+
                $"offset {app.Controller.Location?.Position}, tail length {app.Controller.Location?.Tail.Length}, "+
                $"notice {app.HasNotice}, active {app.Controller.Busy}, interrupted {app.Controller.LastInterruption}");

    private static async Task Inline(App app,Services services,Forms.TextBox edit)
    {
        const string prefix="通过 · 前句 ",tail=" 后句",phrase="  已审阅，同意。  ";
        var entry=new Entry(Guid.NewGuid(),MemoryKind.Snippet,new(ScopeKind.Global,""),"通过")
            { Value=phrase,ShortcutDigit=7 };
        await services.Book.Save(entry);
        var ui=app.Controller;
        edit.Text=prefix+tail;
        edit.Select(prefix.Length,0);
        await BarReady(app,"快捷输入");
        Check(edit.Focused && app.Windows.OfType<DraftWindow>().Count()==0,"tray startup and non-activating toolbar");
        edit.SelectedText="通";
        await Until(()=>ui.Location?.Position==prefix.Length+1);
        Check(ui.Bar?.Mode=="快捷输入","prefix does not trigger");
        edit.SelectedText="过";
        await BarReady(app,"常用语候选");
        Check(edit.Focused && edit.SelectionLength==0,"full name leaves the host focused and caret intact");
        edit.SelectedText="测试";
        await BarReady(app,"快捷输入");
        Check(edit.Text==prefix+"通过测试"+tail,"typing continues without expansion");
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        await app.OnAction(UserAction.Cancel);
        await BarReady(app,"快捷输入");
        Check(edit.Text==prefix+"通过测试通过"+tail,"dismiss preserves the name");
        edit.Select(prefix.Length,6);
        await Until(()=>ui.Location?.Access==Access.Selection,()=>"selection with unchanged caret");
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        Click(BarAction(ui.Bar!,"已审阅"));
        await Until(()=>!ui.Busy);
        Check(edit.Focused && edit.Text==prefix+phrase+tail,"click replaces only the new name, preserving outer spaces");
        await app.Last(true);
        Check(edit.Text==prefix+"通过"+tail && edit.SelectionStart==prefix.Length+2,"undo restores name and caret");
        await Task.Delay(150);
        Check(ui.Bar?.Mode!="常用语候选","undo does not trigger a candidate");
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        Check(edit.Focused && Targets.Foreground==edit.FindForm()!.Handle &&
            BarAction(ui.Bar!,"Alt+1").IsVisible,"Alt+1 registered only while candidate is visible");
        Forms.SendKeys.SendWait("%1");
        await Until(()=>!ui.Busy && ui.Bar?.Mode!="常用语候选");
        Check(edit.Text==prefix+"通过"+phrase+tail,"candidate shortcut uses the same suffix");
        await app.Last(true);
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        await app.OnAction(UserAction.Snippet);
        await BarReady(app,"查找常用语");
        var box=ui.Bar!.Editor!;
        await Until(()=>box.IsKeyboardFocused);
        box.Text="通";
        Click(BarAction(ui.Bar!,"已审阅"));
        await Until(()=>!ui.Busy);
        Check(edit.Focused && edit.Text==prefix+"通过通过"+phrase+tail,"search returns focus and reuses the matching range");
        edit.Select(0,2);
        await app.OnAction(UserAction.DirectSnippet,7);
        await BarReady(app,"替换选区");
        Check(edit.SelectedText=="通过","dedicated shortcut requests approval before overwriting selection");
        Click(BarAction(ui.Bar!,"替换选区"));
        await Until(()=>!ui.Busy);
        Check(edit.Text.StartsWith(phrase,StringComparison.Ordinal),"dedicated selection replacement");
        edit.Clear();
        await app.OnAction(UserAction.DirectSnippet,7);
        Check(edit.Text==phrase,"dedicated fill into an empty field");
        Check(services.Book.All.Count()==1,"no learned snippet feedback");
    }
}
