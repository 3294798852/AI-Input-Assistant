using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Interop;
using System.Windows.Threading;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed partial class InputController : IDisposable
{
    private readonly App app;
    private readonly Services services;
    private readonly Targets targets;
    private readonly Hotkeys keys;
    private readonly FieldEvents events=new();
    private readonly DispatcherTimer timer=new() { Interval=TimeSpan.FromMilliseconds(38) };
    private FieldChange pending;
    private bool inspecting, disposed;
    private CancellationTokenSource? operation;
    private InputSession? current;
    private bool writing;
    private SnippetIndex? shortcuts;
    private int run, runBeforeMove;
    private int limit;
    private string? limitedApp;
    internal InputBar? Bar { get; private set; }
    internal InputField? Location { get; private set; }
    internal bool Busy => operation!=null;
    internal Targets TargetAccess => targets;
    internal string? LastInterruption { get; private set; }
    internal Func<nint,bool>? TestHost { get; set; }

    internal InputController(App app,Services services,Targets targets,Hotkeys keys)
    {
        this.app=app;
        this.services=services;
        this.targets=targets;
        this.keys=keys;
        targets.FieldChanged+=OnProviderChange;
        events.Changed+=Changed;
        timer.Tick+=Inspect;
        Update();
    }

    internal void Update()
    {
        limitedApp=null;
        targets.AllowTemporaryPaste=services.Options.AllowTemporaryPaste;
        shortcuts=services.Book.Snippets;
        var direct=shortcuts.Shortcuts;
        for (int i=0;i<=9;i++)
        {
            if (!direct.ContainsKey(i)) keys.Unregister(UserAction.DirectSnippet,i);
            else if (!keys.Register(UserAction.DirectSnippet,(uint)('0'+i),3,i))
                app.Notify($"Ctrl+Alt+{i} 已被占用，仍可从常用语列表选择。");
        }
        Cancel();
    }

    internal void MemoryChanged()
    {
        if (shortcuts!=services.Book.Snippets) Update();
        else if (current!=null && !writing) Interrupt();
    }

    internal void Refresh() => Changed(FieldChange.Layout);

    private void OnProviderChange(string identity,FieldChange change) =>
        app.Dispatcher.InvokeAsync(() => { if (Location?.Identity==identity) Changed(change); });

    private static bool Hidden(string[] apps,string name) =>
        apps.Contains(name,StringComparer.OrdinalIgnoreCase);

    // Several editors and even non-editable controls can share an HWND.
    // Retire the previous editor's surfaces on either kind of focus change.
    private void LeaveField()
    {
        var previous=Location;
        Location=null;
        run=runBeforeMove=0;
        CloseBar();
        if (previous!=null) app.ClearNotice();
    }

    private void Changed(FieldChange change)
    {
        if (disposed) return;
        if ((change&(FieldChange.Focus|FieldChange.Context))!=0)
        {
            var focus=Targets.Focused();
            if (Bar?.Editor!=null && focus.top==Bar.Handle) return;
            if (Location!=null && (focus.top!=Location.Top || focus.field!=Location.Focus ||
                                   (change&FieldChange.Context)!=0))
            {
                if (Busy)
                {
                    LastInterruption=focus.top!=Location.Top ? "window" :
                        focus.field!=Location.Focus ? "control" : "document";
                    Interrupt();
                }
                LeaveField();
                _=targets.ReleaseProbeAsync();
            }
        }
        if (Busy && (current==null || writing || Bar?.Editor!=null)) return;
        pending|=change;
        if (!inspecting && !timer.IsEnabled) timer.Start();
    }

    private async void Inspect(object? sender,EventArgs e)
    {
        timer.Stop();
        if (disposed || inspecting) return;
        var change=pending;
        pending=FieldChange.None;
        if (Busy)
        {
            if (current is { } active && !writing && Bar?.Editor==null)
            {
                if ((change&(FieldChange.Text|FieldChange.Selection|FieldChange.Focus))!=0 &&
                    !await targets.IsCurrentAsync(active.Target) && active==current && !writing) Interrupt();
                else if ((change&FieldChange.Layout)!=0 && active==current)
                {
                    var next=await targets.ProbeAsync();
                    if (next!=null && current==active) { Location=next; Bar?.Reveal(next); }
                }
            }
            return;
        }
        var (top,_,pid)=Targets.Focused();
        if (top==0 || (app.Isolated ? TestHost?.Invoke(top)!=true : pid==Environment.ProcessId)
            || HwndSource.FromHwnd(top)!=null)
        {
            LeaveField();
            return;
        }
        var prefs=services.Options;
        var index=services.Book.Snippets;
        bool typed=(change&FieldChange.Text)!=0;
        bool check=prefs.SuggestSnippets && (typed || matches.Length>0) && index.Active.Length>0;
        if (!prefs.ShowToolbar && !app.HasNotice && (!prefs.SuggestSnippets || index.Active.Length==0))
        {
            CloseBar();
            if (Location!=null) { Location=null; _=targets.ReleaseProbeAsync(); }
            return;
        }
        int Limit(string name)
        {
            if (limitedApp!=name)
            {
                limit=Hidden(prefs.NoSuggestionApps,name) ? 0 : index.Limit(prefs.Context(name));
                limitedApp=name;
            }
            return limit;
        }
        inspecting=true;
        bool caretEvent=!typed && (change&FieldChange.Selection)!=0;
        var field=await targets.ProbeAsync(check ? Limit : null,caretEvent);
        inspecting=false;
        if (disposed || Busy) return;
        if (pending!=FieldChange.None) timer.Start();
        if (prefs!=services.Options || index!=services.Book.Snippets || top!=Targets.Foreground) return;
        var prior=Location;
        if (field==null) { LeaveField(); return; }
        if (prior!=null && prior.Identity!=field.Identity) LeaveField();
        Location=field;
        if (armed && recovered!=null) { RecoveryButton(field); return; }
        bool same=prior?.Identity==field.Identity;
        bool moved=!same || prior!.Position!=field.Position || prior.Access!=field.Access ||
            (field.Position<0 && prior.Caret!=field.Caret && (change&FieldChange.Layout)==0);
        // Preserve a partially typed name only for a matching, late text notification.
        int preceding=runBeforeMove;
        runBeforeMove=caretEvent && same && moved && !field.Composing && field.Access==Access.Caret ? run : 0;
        if (!same || (!field.Composing && moved && !typed) || field.Access!=Access.Caret) run=0;
        if (!field.Composing && typed && field.Access==Access.Caret && check)
        {
            int entered=field.Advance ?? field.Tail.Length;
            if (entered<0) run=0;
            if (entered>0) run=Math.Min(field.Tail.Length,(same && !moved && preceding>0 ? preceding : run)+entered);
            if (entered==0 && matches.Length==0) typed=false;
        }
        // A refresh after an attempted replacement can first observe our own selection.
        // Only subsequent editing or navigation should retire the outcome.
        if (app.HasNotice && (same && moved && (change&(FieldChange.Text|FieldChange.Selection))!=0 ||
            typed && field.Advance is >0)) app.ClearNotice();
        if (app.HasNotice) return;
        if (check && field.Tail.Length>0 && run>0 && (typed || !moved && matches.Length>0))
        {
            string tail=field.Tail[^Math.Min(run,field.Tail.Length)..];
            var hits=index.Match(prefs.Context(field.App),tail);
            if (hits.Length>0)
            {
                Suggest(field,hits,tail[^hits[0].Key.Length..]);
                return;
            }
        }
        if (prefs.ShowToolbar && !Hidden(prefs.HiddenToolbarApps,field.App)) Toolbar(field);
        else CloseBar();
    }

    private void Toolbar(InputField field)
    {
        string Hint(UserAction action) => keys.AssignedLetter(action) is char key
            ? $"Ctrl+Alt+{key}" : "单击使用，可在「输入与快捷键」中设置快捷键";
        if (Bar?.Mode!="快捷输入")
        {
            var bar=NewBar("快捷输入");
            var row=bar.Row();
            bar.Action(row,"听写","IconMic",async ()=>await app.OnAction(UserAction.Dictate,fromKey:false),
                "Dictate",Hint(UserAction.Dictate));
            bar.Action(row,"改写","IconEdit",async ()=>await app.OnAction(UserAction.Edit,fromKey:false),
                "Rewrite",Hint(UserAction.Edit));
            bar.Action(row,"翻译","IconTranslate",async ()=>await app.OnAction(UserAction.Translate,fromKey:false),
                tip:Hint(UserAction.Translate));
            bar.Action(row,"常用语","IconNote",async ()=>await app.OnAction(UserAction.Snippet,fromKey:false),
                tip:Hint(UserAction.Snippet));
        }
        // Switching between a caret and a selection only changes the highlighted action.
        if (Bar!.DataContext is not Access previous || previous!=field.Access) Bar.DataContext=field.Access;
        Bar.Reveal(field);
    }

    private InputBar NewBar(string mode)
    {
        app.ClearNotice();
        CloseBar();
        var bar=Bar=new InputBar(mode) { CancelOnDismiss=Cancel };
        bar.Closed+=(_,_)=> { if (Bar==bar) Cancel(); };
        bar.Deactivated+=(_,_)=> { if (Bar==bar && bar.Editor!=null && bar.IsEnabled) Interrupt(); };
        return bar;
    }

    internal void CloseBar()
    {
        if (Bar==null) return;
        var previous=Bar;
        Bar=null;
        keys.Unregister(UserAction.Cancel);
        for (int i=0;i<matches.Length;i++) keys.Unregister(UserAction.AcceptSnippet,i);
        matches=[];
        suffix="";
        if (previous.IsVisible) previous.Close();
    }

    private bool TryBegin(out CancellationToken token)
    {
        DiscardRecovery();
        LastInterruption=null;
        operation=new CancellationTokenSource();
        token=operation.Token;
        pending=FieldChange.None;
        run=runBeforeMove=0;
        // Closing a WPF window can synchronously dispatch a focus event. If it
        // cancels this operation, do not capture or select text in the new window.
        app.ClearNotice();
        CloseBar();
        return !token.IsCancellationRequested;
    }

    internal void Cancel()
    {
        var ending=operation;
        operation=null;
        current=null;
        writing=false;
        transcript=null;
        if (ending!=null)
        {
            app.CancelListening();
            app.ClearNotice();
            keys.Unregister(UserAction.Cancel);
        }
        ending?.Cancel();
        ending?.Dispose();
        CloseBar();
        pending=FieldChange.None;
        run=runBeforeMove=0;
        Refresh();
    }

    private void Fail(string reason)
    {
        Cancel();
        app.ShowNotice(reason,5);
    }

    private async Task Commit(Target target,string text,CancellationToken token,Feedback? proof=null)
    {
        if (token.IsCancellationRequested) return;
        writing=true;
        CloseBar();
        app.ClearNotice();
        var result=await targets.CommitAsync(target,text,token);
        if (result.State==WriteState.NotWritten && !token.IsCancellationRequested) KeepTranscript();
        if (!await FinishWrite(result,token)) return;
        if (result.Success) app.AfterCommit(proof,services.Options);
        else app.ShowNotice(result.Detail,6);
    }

    private async Task<bool> FinishWrite(Receipt result,CancellationToken token)
    {
        if (!token.IsCancellationRequested && result.Success) Location=await targets.ProbeAsync();
        if (token.IsCancellationRequested) return false;
        Cancel();
        return true;
    }

    internal async Task<Receipt> Undo()
    {
        if (!TryBegin(out var token)) return new Receipt(Guid.Empty,WriteState.NotWritten,"已取消撤回。");
        writing=true;
        var result=await targets.UndoAsync(token);
        if (await FinishWrite(result,token)) app.ShowNotice(result.Detail,5);
        return result;
    }

    public void Dispose()
    {
        disposed=true;
        targets.FieldChanged-=OnProviderChange;
        events.Dispose();
        timer.Stop();
        Cancel();
    }
}
