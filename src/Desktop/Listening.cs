using System;
using System.Threading.Tasks;
using System.Windows.Threading;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal enum VoiceUse { Body, Requirement, DraftBody, DraftRequirement, Definition }

public partial class App
{
    private SpeechTurn? listening;
    private bool cancelled;
    private bool stopping;
    private MemoryWindow? memory;
    private VoiceUse purpose;
    internal bool Recording => listening!=null;
    private readonly DispatcherTimer held = new() { Interval = TimeSpan.FromMilliseconds(32) };

    internal void OpenMemory(string name="",string seed="",DraftWindow? owner=null,string alias="",bool snippets=false)
    {
        StopObserving();
        if (memory != null) { memory.Present(); return; }
        if (listening!=null) return;
        var window = new MemoryWindow(services,name,seed,owner!=null,alias,snippets);
        memory=window;
        memory.Closed+=(_,_)=>memory=null;
        if (owner==null) { window.Present(); return; }
        window.Owner=owner;
        window.ShowInTaskbar=false;
        if (window.ShowDialog()==true && window.Inserted!=null)
            owner.InsertSnippet(window.Inserted);
    }

    internal void DefineVoice(Action<string> capture,Action<bool> status)
    {
        if (listening!=null) { if (purpose==VoiceUse.Definition) StopListening(); return; }
        CaptureVoice(VoiceUse.Definition,"",false,
            (text,_)=> { capture(text); return Task.CompletedTask; },Notify,status);
    }

    internal void CancelDefinition()
    {
        if (purpose==VoiceUse.Definition) CancelListening();
    }

    private void SpeakRequirement(bool fromKey) => SpeakDraft(VoiceUse.DraftRequirement,fromKey);

    private void SpeakDraft(VoiceUse use,bool fromKey)
    {
        if (listening!=null) { StopListening(); return; }
        if (draft is not { Busy:false } editor) return;
        bool body=use==VoiceUse.DraftBody;
        CaptureVoice(use,"",fromKey,async (text,turn)=>
        {
            if (!editor.IsVisible || draft!=editor) return;
            if (!body) editor.Received(text,turn.TakeRecording());
            else if (editor.Empty)
            {
                editor.ReceiveBody(text);
                editor.Attach(turn.TakeRecording());
                var prefs=services.Options;
                if (prefs.CleanSpeech && prefs.Editor!=null && Intent.NeedsCleaning(text))
                    await editor.CleanVoice();
                else if (prefs.CleanSpeech) editor.LocalPreview();
            }
        },error=> { if (services.Options.Recognizer==null) OpenSettings(Lane.Speech); else Notify(error); },
            active=>editor.Hearing(active,body));
    }

    internal void CaptureVoice(VoiceUse use,string name,bool fromKey,Func<string,SpeechTurn,Task> completed,
        Action<string> failed,Action<bool>? status=null)
    {
        if (listening!=null) return;
        var prefs=services.Options;
        Plan? plan;
        try { plan=prefs.Resolve(Lane.Speech); }
        catch (AssistantException error) { failed(error.Message); return; }
        if (plan==null) { failed("请先设置语音识别。"); return; }
        var terms=use==VoiceUse.Definition ? [] : services.Book.Index(prefs.Context(name)).ForSpeech(plan,prefs);
        var job=new SpeechJob(plan,terms);
        purpose=use;
        cancelled=stopping=false;
        var action=use switch
        {
            VoiceUse.Definition=>"定义记忆",
            VoiceUse.Requirement or VoiceUse.DraftRequirement=>"口述要求",
            _=>"听写"
        };
        void Cancel()
        {
            CancelListening();
            if (use is VoiceUse.Body or VoiceUse.Requirement) Controller.Cancel();
        }
        ShowNotice($"正在准备{action}…",0,("停止",StopListening),("取消",Cancel));
        var bar=notice!;
        hotkeys.Register(UserAction.Cancel,0x1B,0);
        status?.Invoke(true);
        var caption=new Progress<string>(s=>
        {
            if (notice!=bar || stopping || cancelled || string.IsNullOrWhiteSpace(s)) return;
            bar.SetText(s.Length>64 ? "…"+s[^64..] : s);
        });
        var turn=new SpeechTurn(job,services.Input,prefs.Device,services.Speech,
            ()=>Dispatcher.InvokeAsync(()=>
            {
                if (notice==bar && !stopping && !cancelled) bar.SetText($"{action}中  ·  {plan.Receiver}");
            }),caption);
        listening=turn;
        bar.ShowMeter(turn.Audio);
        if (fromKey && prefs.HoldToSpeak)
        {
            held.Tick+=HeldKey;
            held.Start();
        }
        _=FinishListening();

        async Task FinishListening()
        {
            await using var owner=turn;
            string text="",failure="";
            try { text=(await turn.Result).Text; }
            catch (OperationCanceledException) { return; }
            catch (AssistantException error) { failure=error.Message; }
            finally
            {
                held.Stop();
                held.Tick-=HeldKey;
                listening=null;
                status?.Invoke(false);
                hotkeys.Unregister(UserAction.Cancel);
                if (notice==bar) bar.Close();
            }
            if (cancelled) return;
            if (failure.Length>0) failed(failure);
            else await completed(text,turn);
        }
    }

    private void HeldKey(object? sender,EventArgs e)
    {
        if (!Hotkeys.IsDown(services.Options.SpeakKey)) StopListening();
    }

    private void StopListening()
    {
        if (listening==null || stopping) return;
        stopping=true;
        held.Stop();
        notice?.SetText("正在收齐终稿…");
        listening.Stop();
    }

    internal void CancelListening()
    {
        if (listening==null) return;
        cancelled=true;
        held.Stop();
        listening.Cancel();
        notice?.Close();
    }
}
