using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal sealed partial class InputController
{
    private string? transcript,recovered;
    private bool armed;

    private async Task<InputSession?> Bind(UserAction action,CancellationToken token,Target? existing=null,Guid? proof=null)
    {
        var origin=Targets.Focused();
        var target=existing ?? await targets.CaptureAsync();
        if (token.IsCancellationRequested) return null;
        if (!target.Writable) { Fail(target.Hint); return null; }
        if (Location?.Top!=origin.top || Location.Focus!=origin.field || Location.Access!=target.Access)
        {
            var location=await targets.ProbeAsync();
            if (token.IsCancellationRequested) return null;
            if (location?.Top!=origin.top || location.Focus!=origin.field)
            {
                Fail("输入位置已变化，请重新选择。");
                return null;
            }
            Location=location;
        }
        return current=new InputSession(proof ?? Guid.NewGuid(),action,target,services.Options,services.Book.Revision);
    }

    private InputBar Panel(string title)
    {
        app.ClearNotice();
        var bar=NewBar(title);
        keys.Register(UserAction.Cancel,0x1B,0);
        return bar;
    }

    private void Configure(Lane lane,string message)
    {
        if (transcript!=null) KeepTranscript();
        Cancel();
        app.ShowNotice(message,8,("设置",()=> { app.ClearNotice(); app.OpenSettings(lane); })).DismissOnClick();
    }

    internal async Task Dictate(bool fromKey)
    {
        if (!TryBegin(out var token)) return;
        var active=await Bind(UserAction.Dictate,token);
        if (active==null) return;
        void Record(bool hold)
        {
            if (token.IsCancellationRequested) return;
            CloseBar();
            app.CaptureVoice(VoiceUse.Body,active.Target.App,hold,
                (text,_)=>ProcessDictation(active,text,token),
                error=> { if (!token.IsCancellationRequested) Configure(Lane.Speech,error); });
        }
        if (active.Target.Access==Access.Caret) { Record(fromKey); return; }
        var bar=Panel("替换选区");
        var row=bar.Row();
        bar.Action(row,"用听写替换选中内容","IconMic",()=>Record(false),"Primary");
        bar.Action(row,"取消","",Cancel);
        bar.Reveal(Location);
    }

    private async Task ProcessDictation(InputSession active,string text,CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        transcript=text;
        if (!await Valid(active,token)) return;
        var prefs=active.Options;
        if (prefs.CleanSpeech && prefs.Editor!=null && Intent.NeedsCleaning(text))
        {
            await Produce(active,text,new("",RequirementOrigin.Shortcut),token);
            return;
        }
        var references=services.Book.Index(active.Context).Lookup(text);
        var local=prefs.CleanSpeech ? LocalEdits.Preview(text,references) : null;
        if (local!=null)
        {
            var request=new Draft(text).Prepare(EditKind.Clean,new("",RequirementOrigin.Shortcut));
            var review=Intent.Check(request,local with { Issues=[] });
            await Present(active,text,local.Text,Authorship.Memory,[],review,token);
            return;
        }
        string[] ambiguous=references.Hits.Where(h=>h.Conflict || h.Alternative)
            .Select(h=>$"核对术语　{h.Match} → {h.Item.Key}").Distinct().ToArray();
        await Present(active,text,text,Authorship.Voice,[],new(ambiguous,[]),token);
    }

    private async Task<bool> Valid(InputSession active,CancellationToken token)
    {
        if (token.IsCancellationRequested) return false;
        var valid=await targets.IsCurrentAsync(active.Target);
        if (token.IsCancellationRequested) return false;
        if (!valid) { Interrupt(); return false; }
        return true;
    }

    private async Task Produce(InputSession active,string source,Requirement instruction,CancellationToken token,
        bool oneTime=false,Action? retry=null)
    {
        bool voice=active.Action==UserAction.Dictate;
        try
        {
            var plan=active.Options.Resolve(Lane.Text);
            if (plan==null) { Configure(Lane.Text,"请先设置文字模型。"); return; }
            if (!oneTime && (voice || instruction.Origin==RequirementOrigin.Voice) &&
                !plan.Model.Protocol.Managed() && !plan.Model.AllowTranscript)
            {
                var gate=Panel("确认转写接收方");
                gate.Paragraph($"将{(voice ? "听写正文" : "选区和口述要求")}交给 {plan.Receiver} 处理？");
                var controls=gate.Row();
                gate.Action(controls,"仅此次允许","IconCheck",
                    async ()=>await Produce(active,source,instruction,token,true,retry),"Primary");
                if (voice) gate.Action(controls,"直接写原话","",()=>_=Raw(active,source,token));
                gate.Action(controls,"取消","",Cancel);
                gate.Reveal(Location);
                return;
            }
            CloseBar();
            if (!await Valid(active,token)) return;
            var work=services.Prepare(new Draft(source),voice ? EditKind.Clean : EditKind.Edit,
                instruction,plan,active.Context);
            keys.Register(UserAction.Cancel,0x1B,0);
            app.ShowNotice(voice ? "正在整理听写…" : "正在改写选区…",0,("取消",Cancel));
            var (answer,review)=await services.Generate(work,token);
            if (!await Valid(active,token)) return;
            await Present(active,source,answer.Text,Authorship.Model,work.Request.Instructions,review,token,retry);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (AssistantException error)
        {
            if (!await Valid(active,token)) return;
            var bar=Panel(voice ? "整理失败" : "改写失败");
            bar.Paragraph(error.Message);
            var row=bar.Row();
            if (voice) bar.Action(row,"写入原话","IconMic",async ()=>await Raw(active,source,token),"Primary");
            if (retry!=null) bar.Action(row,"修改要求","IconEdit",retry,"Primary");
            bar.Action(row,"取消","",Cancel);
            bar.Reveal(Location);
        }
    }

    private Task Raw(InputSession active,string text,CancellationToken token) =>
        Commit(active.Target,text,token,active.Evidence(text,text,Authorship.Voice,[]));

    private async Task Present(InputSession active,string source,string result,Authorship author,
        Requirement[] instructions,Review review,CancellationToken token,Action? retry=null)
    {
        if (token.IsCancellationRequested) return;
        if (active.Target.Access==Access.Selection && active.Target.Text==result)
        {
            Fail("已保留原文。");
            return;
        }
        Task Apply() => Commit(active.Target,result,token,active.Evidence(source,result,author,instructions));
        if (!active.Options.Preview && !review.NeedsConfirmation)
        {
            await Apply();
            return;
        }
        bool voice=active.Action==UserAction.Dictate;
        var bar=Panel(review.NeedsConfirmation ? "需要核对" : "写入前预览");
        if (review.NeedsConfirmation) bar.Paragraph(string.Join("\n",review.Warnings),true);
        bar.Paragraph(result);
        var row=bar.Row();
        bar.Action(row,review.NeedsConfirmation ? "采用变更" : "写入","IconCheck",async ()=>await Apply(),"Primary");
        if (voice && result!=source) bar.Action(row,"用原话","",async ()=>await Raw(active,source,token));
        if (retry!=null) bar.Action(row,"修改要求","IconEdit",retry);
        bar.Action(row,voice ? "取消" : "保留原文","",Cancel);
        bar.Reveal(Location);
    }

    private void KeepTranscript()
    {
        if (transcript==null) return;
        recovered=transcript;
        app.RecoveryAvailable(true);
    }

    private void Interrupt()
    {
        if (!writing) KeepTranscript();
        Cancel();
    }

    internal void DiscardRecovery()
    {
        recovered=null;
        armed=false;
        app.RecoveryAvailable(false);
    }

    internal void ArmRecovery()
    {
        if (recovered==null || Busy) return;
        armed=true;
        app.Notify("请在要插入的位置单击，再点「插入上次听写」。");
        Refresh();
    }

    private void RecoveryButton(InputField field)
    {
        if (Bar?.Mode=="取回听写") { Bar.Reveal(field); return; }
        var bar=Panel("取回听写");
        var row=bar.Row();
        bar.Action(row,"插入上次听写","IconMic",async ()=>
        {
            if (recovered==null) return;
            if (Location?.Access!=Access.Caret) { app.Notify("请先单击要插入的位置。"); return; }
            string text=recovered;
            if (!TryBegin(out var token)) return;
            transcript=text;
            var active=await Bind(UserAction.Dictate,token);
            if (active==null) return;
            if (active.Target.Access!=Access.Caret) { KeepTranscript(); Fail("请先定位光标。"); return; }
            await Commit(active.Target,text,token);
        },"Primary");
        bar.Action(row,"放弃","",()=> { DiscardRecovery(); Cancel(); });
        bar.Reveal(field);
    }
}
