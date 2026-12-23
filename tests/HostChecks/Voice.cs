using InputAssistant.Core;
using InputAssistant.Desktop;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static string Describe(App app) =>
        $"mode={app.Controller.Bar?.Mode}, active={app.Controller.Busy}, recording={app.Recording}, "+
        $"message={app.Windows.OfType<Notice>().FirstOrDefault()?.Message}";

    private static async Task Say(App app,SyntheticInput input,bool button=false)
    {
        int count=input.Starts;
        if (button)
        {
            await BarReady(app,"快捷输入");
            Click(BarAction(app.Controller.Bar!,"听写"));
        }
        else await app.OnAction(UserAction.Dictate);
        await Until(()=>input.Starts>count,()=>Describe(app));
        await app.OnAction(UserAction.Dictate);
    }

    private static async Task Voice(App app,Services services,Controlled server,SyntheticInput input,Forms.TextBox edit)
    {
        var speech=server.Speech(Protocol.CustomSpeech);
        var before=services.Options;
        await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection));
        string original=edit.Text;
        var controller=app.Controller;
        await app.OnAction(UserAction.Dictate);
        await BarReady(app,"替换选区");
        Check(!app.Recording && edit.Focused && edit.SelectionLength>0,"selection requires explicit replace before recording");
        await app.OnAction(UserAction.Cancel);
        edit.Select(3,0);
        await Say(app,input,true);
        await Until(()=>!controller.Busy,()=>Describe(app));
        Check(edit.Focused && edit.Text==original.Insert(3,Controlled.Phrase) && server.ChatCount==0,
            "V01 raw transcript at the caret, no generation, no focus transfer "+Describe(app));
        Check(!app.Windows.OfType<DraftWindow>().Any(),"no external editor");
        await app.Last(true);
        Check(edit.Text==original,"V02 voice undo");
        await app.OnAction(UserAction.Dictate);
        await Until(()=>input.Starts==2);
        await app.OnAction(UserAction.Cancel);
        await Until(()=>!app.Recording && !controller.Busy);
        Check(edit.Text==original,"cancelled capture leaves the target alone");

        const string text="明天下午三点开会，材料我来发。";
        server.CustomTranscript="嗯，"+text;
        server.Example=(server.CustomTranscript,"",text);
        await Say(app,input);
        await Until(()=>!controller.Busy,()=>Describe(app));
        Check(edit.Text==original.Insert(3,text) && server.ChatCount==1,"spoken filler removed, time retained "+Describe(app));
        await app.Last(true);
        server.Example=(server.CustomTranscript,"",text.Replace("三点","四点"));
        await Say(app,input);
        await BarReady(app,"需要核对");
        Check(edit.Text==original && edit.Focused,"unrequested date change held before writing");
        Click(BarAction(controller.Bar!,"用原话"));
        await Until(()=>!controller.Busy);
        Check(edit.Text==original.Insert(3,server.CustomTranscript),"verbatim speech remains an explicit option");
        await app.Last(true);
        server.ReleaseAnswer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        await Say(app,input);
        await Until(()=>server.ChatCount==3,()=>Describe(app));
        await app.OnAction(UserAction.Dictate);
        edit.Select(0,0);
        await Until(()=>!controller.Busy,()=>Describe(app));
        server.ReleaseAnswer.SetResult();
        Check(edit.Text==original && input.Starts==5,"late response and duplicate trigger cannot write after moving");
        controller.ArmRecovery();
        await BarReady(app,"取回听写");
        Click(BarAction(controller.Bar!,"插入上次听写"));
        await Until(()=>!controller.Busy);
        Check(edit.Text==server.CustomTranscript+original,"explicit recovery inserts only at newly chosen caret");
    }
}
