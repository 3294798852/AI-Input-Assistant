using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

public partial class App
{
    private SpeechTurn? listening;
    private bool cancelled;
    private bool stopping;
    private MemoryWindow? memory;
    private Action<string>? definition;
    private Action<bool>? definitionStatus;
    private readonly DispatcherTimer held = new() { Interval = TimeSpan.FromMilliseconds(32) };

    internal void OpenMemory(string name="",string seed="",DraftWindow? owner=null,string alias="",bool snippets=false)
    {
        StopObserving();
        if (memory != null) { memory.Activate(); return; }
        if (listening!=null || settings!=null) return;
        var window = new MemoryWindow(services,name,seed,owner!=null,alias,snippets);
        memory=window;
        if (owner!=null) memory.Owner=owner;
        memory.Closed+=(_,_)=>memory=null;
        if (window.ShowDialog()==true && owner!=null && window.Inserted!=null)
            owner.InsertSnippet(window.Inserted);
    }

    internal void DefineVoice(Action<string> capture,Action<bool> status)
    {
        if (definition != null) { StopListening(); return; }
        if (listening != null) return;
        definition=capture;
        definitionStatus=status;
        status(true);
        BeginListening(Target.NoTarget("定义记忆"),null,false);
        if (listening==null) { status(false); definition=null; definitionStatus=null; }
    }

    internal void CancelDefinition()
    {
        if (definition==null) return;
        CancelListening();
    }

    private void SpeakRequirement(bool fromKey)
    {
        if (listening != null) { StopListening(); return; }
        if (draft != null && !draft.Busy)
            BeginListening(Target.NoTarget("口述要求"), draft, fromKey);
    }

    private void BeginListening(Target target, DraftWindow? panel, bool fromKey, bool intoBody = false)
    {
        var prefs = services.Options;
        Plan? plan;
        try { plan = prefs.Resolve(Lane.Speech); }
        catch (AssistantException e) { Notify(e.Message); return; }
        if (plan == null)
        {
            if (panel != null) OpenSettings(Lane.Speech);
            else Notify("请先在设置中启用语音识别。");
            return;
        }
        string[] terms = definition==null ? services.Book.Index(prefs.Context(panel?.HostApp ?? target.App))
            .ForSpeech(plan,prefs) : [];
        var job = new SpeechJob(plan, terms);
        cancelled = stopping = false;
        var action = definition!=null ? "定义记忆" : panel == null || intoBody ? "听写" : "口述要求";
        ShowNotice($"正在准备{action}…", 0, ("停止",StopListening), ("取消",CancelListening));
        var bar = notice!;
        hotkeys.Register(UserAction.Cancel,0x1B,0);
        panel?.Hearing(true, intoBody);
        var caption = new Progress<string>(s =>
        {
            if (notice != bar || stopping || cancelled || string.IsNullOrWhiteSpace(s)) return;
            bar.SetText(s.Length > 64 ? "…" + s[^64..] : s);
        });
        var turn = new SpeechTurn(job,services.Input,prefs.Device,services.Speech,
            () => Dispatcher.InvokeAsync(() =>
            {
                if (notice == bar && !stopping && !cancelled) bar.SetText($"{action}中  ·  {plan.Receiver}");
            }), caption);
        listening = turn;
        bar.ShowMeter(turn.Audio);
        if (fromKey && prefs.HoldToSpeak)
        {
            held.Tick += HeldKey;
            held.Start();
        }
        _ = FinishListening(turn, panel, target, prefs, intoBody);
    }

    private void HeldKey(object? sender, EventArgs e)
    {
        if (!Hotkeys.IsDown(services.Options.SpeakKey)) StopListening();
    }

    private void StopListening()
    {
        if (listening == null || stopping) return;
        stopping = true;
        held.Stop();
        notice?.SetText("正在收齐终稿…");
        listening.Stop();
    }

    private void CancelListening()
    {
        if (listening == null) return;
        cancelled = true;
        held.Stop();
        listening.Cancel();
        notice?.Close();
    }

    private async Task FinishListening(SpeechTurn turn, DraftWindow? panel, Target target, Preferences prefs, bool intoBody)
    {
        await using var owner = turn;
        var define=definition;
        Transcription result;
        try { result = await turn.Result; }
        catch (OperationCanceledException) { return; }
        catch (AssistantException e) { if (!cancelled) Notify(e.Message); return; }
        finally
        {
            held.Stop();
            held.Tick -= HeldKey;
            listening = null;
            definition = null;
            definitionStatus?.Invoke(false);
            definitionStatus = null;
            hotkeys.Unregister(UserAction.Cancel);
            notice?.Close();
            panel?.Hearing(false, intoBody);
        }
        if (cancelled) return;
        if (define!=null) { define(result.Text); return; }
        if (panel != null)
        {
            if (!panel.IsVisible || draft != panel) return;
            if (!intoBody) panel.Received(result.Text,turn.TakeRecording());
            else if (panel.Empty)
            {
                panel.ReceiveBody(result.Text);
                await PreviewSpeech(panel, turn, target, prefs, Intent.NeedsCleaning(result.Text));
            }
            return;
        }

        string text = result.Text;
        bool needsClean = Intent.NeedsCleaning(text);
        var stamp = session;
        var references = services.Book.Index(prefs.Context(target.App)).Lookup(text);
        if (!prefs.Preview && !target.PreviewOnly && target.Access == Access.Caret && !needsClean && Intent.Facts(text).Length == 0 &&
            references.Hits.Length == 0)
        {
            var written = await targets.CommitAsync(target,text);
            if (session != stamp) return;
            if (written.Success)
            {
                Feedback? feedback = prefs.Learn ? new(Guid.NewGuid(),prefs.Context(target.App),text,text,text,false,
                    [new(0,text.Length,Authorship.Voice)],[],services.Book.Revision) : null;
                AfterCommit(feedback,prefs);
                return;
            }
            if (written.State == WriteState.Unknown) target = Target.NoTarget(written.Detail);
        }
        if (target.Writable && !await targets.IsCurrentAsync(target))
            target = Target.NoTarget("原位置已变化，保留本次转写。");
        if (session != stamp) return;
        ShowDraft(target,text);
        await PreviewSpeech(draft!, turn, target, prefs, needsClean);
    }

    private async Task PreviewSpeech(DraftWindow window, SpeechTurn turn, Target target, Preferences prefs, bool needsClean)
    {
        window.Attach(turn.TakeRecording());
        if (needsClean && prefs.CleanSpeech && prefs.Editor != null && services.Options == prefs)
            await window.CleanVoice();
        else if (prefs.CleanSpeech && services.Options == prefs && target.Writable)
            window.LocalPreview();
    }
}
