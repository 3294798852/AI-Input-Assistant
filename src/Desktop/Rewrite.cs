using System;
using System.Threading;
using System.Threading.Tasks;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal sealed partial class InputController
{
    private const string RequestMode="改写要求";

    internal async Task TransformSelection(UserAction action,bool again=false,Guid? proof=null)
    {
        if (!TryBegin(out var token)) return;
        var selected=again ? await targets.SelectLastAsync(token) : null;
        if (token.IsCancellationRequested) return;
        var active=await Bind(action,token,selected,proof);
        if (active==null) return;
        if (active.Target.Access!=Access.Selection || string.IsNullOrWhiteSpace(active.Target.Text))
        {
            Fail(action==UserAction.Translate ? "请先选中要翻译的文字。" : "请先选中要改的文字。");
            return;
        }
        if (action==UserAction.Translate) { await Translate(active,token); return; }
        if (active.Options.Editor==null) { Configure(Lane.Text,"请先设置文字模型。"); return; }
        Request(active,token);
    }

    private async Task Translate(InputSession active,CancellationToken token)
    {
        try
        {
            var plan=active.Options.Resolve(Lane.Translation);
            if (plan==null) { Configure(Lane.Translation,"请先配置文字模型或专用翻译服务。"); return; }
            if (!await Valid(active,token)) return;
            keys.Register(UserAction.Cancel,0x1B,0);
            app.ShowNotice("正在翻译选区…",0,("取消",Cancel));
            var source=active.Target.Text;
            var (text,review)=await services.Translate(plan,source,active.Options.Translation,token);
            if (!await Valid(active,token)) return;
            await Present(active,source,text,Authorship.Model,[],review,token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (AssistantException error)
        {
            if (await Valid(active,token)) Configure(Lane.Translation,"翻译失败。"+error.Message);
        }
    }

    private void Request(InputSession active,CancellationToken token,Requirement? previous=null)
    {
        if (token.IsCancellationRequested) return;
        app.ClearNotice();
        var bar=NewBar(RequestMode);
        var row=bar.Row();
        var origin=previous?.Origin ?? RequirementOrigin.Keyboard;
        void Dismiss() => _=ReturnFocus(active.Target,bar,token);
        void Submit()
        {
            if (bar.Composing || bar.Editor==null) return;
            var text=bar.Editor.Text.Trim();
            if (text.Length==0) { bar.Editor.Focus(); return; }
            var instruction=new Requirement(text,origin);
            _=ReturnFocus(active.Target,bar,token,()=>Rewrite(active,instruction,token));
        }
        var box=bar.Input(row,"打算怎么改？",Submit,Dismiss);
        System.Windows.DataObject.AddPastingHandler(box,(_,_)=>
        {
            if (origin!=RequirementOrigin.Voice) origin=RequirementOrigin.Paste;
        });
        if (previous!=null)
        {
            box.Text=previous.Text;
            box.CaretIndex=box.Text.Length;
        }
        bar.Action(row,"口述","IconMic",async ()=>await SpeakInstruction(false),tip:"口述修改要求");
        bar.Action(row,"改写","IconNext",Submit,"Primary","回车提交");
        bar.Action(row,"×","",Dismiss,tip:"取消改写");
        bar.Reveal(Location);
    }

    private Task Rewrite(InputSession active,Requirement instruction,CancellationToken token) =>
        Produce(active,active.Target.Text,instruction,token,retry:()=>Request(active,token,instruction));

    internal async Task SpeakInstruction(bool fromKey)
    {
        if (current is not { Action:UserAction.Edit } active || operation==null ||
            Bar is not { Mode:RequestMode,Editor:{ } box,Composing:false } bar) return;
        var token=operation.Token;
        string prefix=box.Text.Trim();
        await ReturnFocus(active.Target,bar,token,()=>
        {
            app.CaptureVoice(VoiceUse.Requirement,active.Target.App,fromKey,
                (text,_)=>Rewrite(active,new Requirement(prefix.Length==0 ? text : prefix+" "+text,
                    RequirementOrigin.Voice),token),
                error=> { if (!token.IsCancellationRequested) Configure(Lane.Speech,error); });
            return Task.CompletedTask;
        });
    }
}
