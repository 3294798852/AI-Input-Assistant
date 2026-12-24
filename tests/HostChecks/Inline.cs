using Button=System.Windows.Controls.Button;
using System.Windows.Media;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static Button BarAction(System.Windows.DependencyObject bar,string text)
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
                $"offset {app.Controller.Location?.Position}, composing {app.Controller.Location?.Composing}, "+
                $"tail length {app.Controller.Location?.Tail.Length}, "+
                $"notice {app.HasNotice}, active {app.Controller.Busy}, interrupted {app.Controller.LastInterruption}");

    // Requires an active Chinese Pinyin IME. Only this offline fixture can receive keys.
    private static async Task Pinyin(App app,nint webTop,bool snippet=false)
    {
        var ui=app.Controller;
        await BarReady(app,"快捷输入");
        var initial=ui.Bar!;
        var identity=ui.Location!.Identity;
        async Task Key(ushort key,bool composing)
        {
            var previous=ui.Location;
            var focus=System.Windows.Automation.AutomationElement.FocusedElement;
            Check(app.Isolated && previous?.Identity==identity && focus?.Current.AutomationId=="ime-fixture" &&
                focus.Current.HasKeyboardFocus && Forms.Control.ModifierKeys==Forms.Keys.None &&
                Targets.Foreground==webTop,"key limited to the offline Pinyin editor");
            Check(SendKeysToPrompt(2,[new() {Type=1,Code=key},new() {Type=1,Code=key,Flags=2}],
                System.Runtime.InteropServices.Marshal.SizeOf<TestKey>())==2,"controlled IME key delivered");
            await Until(()=>ui.Location is { } next && !ReferenceEquals(previous,next) && next.Composing==composing,
                ()=>$"key {key}, expected composing={composing}, observed {ui.Location?.Composing}, "+Describe(app));
            if (snippet && !composing) return;
            Check(ui.Bar==initial && initial.IsVisible && ui.Location?.Identity==identity &&
                (!composing || ui.Location.Tail.Length==0),"toolbar stays attached and preedit is excluded");
        }
        if (snippet)
        {
            foreach (char letter in "TONGGUO") await Key(letter,true);
            await Key(32,false);
            return;
        }
        await Key('Z',true); await Key('I',true); await Key(32,false);
        await Key(188,false); // punctuation
        await Key('Z',true); await Key('I',true); await Key(32,false);
        await Key('Z',true); await Key(27,false); // cancel preedit
        await PressToolbar(app,"常用语");
        await BarReady(app,"查找常用语");
        Click(BarAction(ui.Bar!,"×"));
        await Until(()=>Targets.Foreground==webTop && ui.Bar?.Mode=="快捷输入",()=>Describe(app));
        Check(ui.Location?.Identity==identity,"picker returned to the same field");
    }

    private static async Task CandidateKey(App app)
    {
        var ui=app.Controller;
        bool Ready() => app.Isolated && ui.TestHost?.Invoke(Targets.Foreground)==true &&
            ui.Bar is { Mode:"常用语候选" } bar && BarAction(bar,"Alt+1").IsVisible;
        Check(Ready() && Forms.Control.ModifierKeys==Forms.Keys.None,"Alt+1 registered on the controlled candidate");
        TestKey Key(ushort code,bool up=false)=>new() {Type=1,Code=code,Flags=up ? 2u : 0u};
        int size=System.Runtime.InteropServices.Marshal.SizeOf<TestKey>();
        SendKeysToPrompt(1,[Key(18)],size);
        try
        {
            await Task.Delay(70);
            Check(Ready() && SendKeysToPrompt(2,[Key('1'),Key('1',true)],size)==2,"deliver the registered digit");
            await Until(()=>ui.Busy || ui.Bar?.Mode!="常用语候选",()=>Describe(app));
        }
        finally { SendKeysToPrompt(1,[Key(18,true)],size); }
        await Until(()=>!ui.Busy,()=>Describe(app));
    }

    private static async Task DismissMessage(App app)
    {
        var notice=app.Windows.OfType<Notice>().Single();
        // Capture can start before the meter and elapsed time have been measured.
        await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
        await ClickToolbarElement(app,Descendant<System.Windows.Controls.TextBlock>(notice));
        Check(!app.HasNotice && !notice.IsVisible,"one click on the message dismisses "+notice.Message);
    }

    private static async Task ClickPastText(App app,Forms.TextBox edit)
    {
        // Click the existing caret. No focus or selection change can dismiss the notice for us.
        int clicks=0,caret=edit.SelectionStart;
        void Count(object? sender,Forms.MouseEventArgs e)=>clicks++;
        var at=edit.PointToScreen(new System.Drawing.Point(edit.ClientSize.Width-15,edit.Font.Height/2));
        var saved=Forms.Cursor.Position;
        edit.MouseDown+=Count;
        try
        {
            Check(app.Isolated && app.Controller.TestHost!(Targets.Foreground) && edit.Focused &&
                caret==edit.TextLength && WindowFromPoint(at)==edit.Handle,"controlled host at end of line");
            Forms.Cursor.Position=at;
            Check(Forms.Cursor.Position==at && WindowFromPoint(at)==edit.Handle,"outside click targets the same editor");
            mouse_event(2,0,0,0,0);
            mouse_event(4,0,0,0,0);
            await Until(()=>clicks==1 && !app.HasNotice,()=>Describe(app)+$" clicks={clicks}");
            Check(edit.Focused && edit.SelectionStart==caret && edit.SelectionLength==0,"outside click delivered once without moving");
        }
        finally
        {
            edit.MouseDown-=Count;
            if (Forms.Cursor.Position==at) Forms.Cursor.Position=saved;
        }
    }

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
        int position=edit.SelectionStart;
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        Check(edit.Text==prefix+"通过测试通过"+tail,$"candidate before dismiss (start={position}, caret={edit.SelectionStart}, length={edit.TextLength})");
        int changes=0;
        void CountChanges(object? sender,EventArgs args)=>changes++;
        edit.TextChanged+=CountChanges;
        await app.OnAction(UserAction.Cancel);
        await BarReady(app,"快捷输入");
        edit.TextChanged-=CountChanges;
        Check(changes==0 && edit.Text==prefix+"通过测试通过"+tail,
            $"dismiss preserves the name (edits={changes}, caret={edit.SelectionStart}, length={edit.TextLength})");
        edit.Select(prefix.Length,6);
        await Until(()=>ui.Location?.Access==Access.Selection,()=>"selection with unchanged caret");
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        Click(BarAction(ui.Bar!,"已审阅"));
        await Until(()=>!ui.Busy);
        Check(edit.Focused && edit.Text==prefix+phrase+tail,"click replaces only the new name, preserving outer spaces");
        await DismissMessage(app);
        Check(edit.Text==prefix+phrase+tail && edit.Focused && !ui.Busy,"dismiss is neither rewrite nor undo");
        await app.Last(true);
        Check(edit.Text==prefix+"通过"+tail && edit.SelectionStart==prefix.Length+2,"undo restores name and caret");
        await DismissMessage(app);
        await Task.Delay(150);
        Check(ui.Bar?.Mode!="常用语候选","undo does not trigger a candidate");
        edit.SelectedText="通过";
        await BarReady(app,"常用语候选");
        await CandidateKey(app);
        Check(edit.Text==prefix+"通过"+phrase+tail,"candidate shortcut uses the same suffix");
        await ClickToolbarElement(app,BarAction(app.Windows.OfType<Notice>().Single(),"撤回"));
        await Until(()=>!ui.Busy);
        Check(edit.Text==prefix+"通过通过"+tail,"notice action restores exactly the accepted name");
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
        await ClickToolbarElement(app,BarAction(app.Windows.OfType<Notice>().Single(),"再改"));
        await BarReady(app,"改写要求");
        Check(!app.HasNotice && edit.SelectedText==phrase,"rewrite button opens the instruction editor for the correct span");
        Click(BarAction(ui.Bar!,"×"));
        await Until(()=>!ui.Busy && edit.Focused);
        edit.Clear();
        await app.OnAction(UserAction.DirectSnippet,7);
        Check(edit.Text==phrase,"dedicated fill into an empty field");
        await ClickPastText(app,edit);
        app.ShowNotice("未能确认完整写入。",0);
        await app.SetToolbar(visible:false);
        Check(!app.HasNotice && ui.Bar==null && edit.Text==phrase,"hiding clears even an untimed notice without acting");
        Check(services.Book.All.Count()==1,"no learned snippet feedback");
    }
}
