using System.Runtime.InteropServices;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task TranslateSelection(App app,Services services,Controlled host)
    {
        string source=host.Example.Source;
        host.Example=(source,new TranslationJob(source,services.Options.Translation).Instruction,
            "Delivery of v2.1 is tentatively scheduled for Tuesday.");
        await BarReady(app,"快捷输入");
        await PressToolbar(app,"翻译");
        await Until(()=>!app.Controller.Busy,()=>Describe(app));
        Check(host.ChatCount==1,"one translation request · "+Describe(app));
    }

    private static async Task CheckTranslation(App app,Services services,Controlled host,Forms.TextBox edit)
    {
        var ui=app.Controller;
        const string chinese="项目暂定周二交付 v2.1。";
        const string english="The project is tentatively due on Tuesday v2.1.";
        var original=edit.Text;
        int enter=0;
        edit.KeyDown+=(_,e)=> { if (e.KeyCode==Forms.Keys.Enter) enter++; };
        void Reply(string source,string result)
        {
            host.Example=(source,new TranslationJob(source,services.Options.Translation).Instruction,result);
        }
        void Select(string text)
        {
            edit.Text="前文 "+text+" 尾段";
            edit.Select(3,text.Length);
        }

        Reply(chinese,english);
        await BarReady(app,"快捷输入");
        await PressToolbar(app,"翻译");
        await Until(()=>!ui.Busy,()=>Describe(app));
        Check(edit.Focused && edit.Text=="前文 "+english+" 尾段" && host.ChatCount==1 &&
            !app.Windows.OfType<DraftWindow>().Any(),"toolbar directly translates just the selection · "+Describe(app));
        await app.Last(true);
        Check(edit.Text==original,"undo the translation in place");

        Select(english);
        Reply(english,chinese);
        // Isolated runs don't register application-wide shortcuts. Bind just the real translation key for this fixture.
        using (var keys=new Hotkeys())
        {
            var invoked=new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            keys.Triggered+=(action,slot)=>invoked.TrySetResult(app.OnAction(action,slot));
            Check(services.Options.TranslateKey=='Y' && keys.Register(UserAction.Translate,'Y') &&
                edit.Focused && app.Controller.TestHost!(Targets.Foreground),"Ctrl+Alt+Y bound to the controlled editor");
            TestKey Key(ushort code,bool release=false) => new() { Type=1, Code=code, Flags=release ? 2u : 0u };
            Check(SendKeysToPrompt(6,[Key(17),Key(18),Key('Y'),Key('Y',true),Key(18,true),Key(17,true)],
                Marshal.SizeOf<TestKey>())==6,"deliver real translation chord");
            await invoked.Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(8));
        }
        Check(edit.Text==original && host.ChatCount==2 && enter==0,"hotkey translates English to Chinese without Enter");
        Select(chinese);
        Reply(chinese,"The project is due on Tuesday v3.0.");
        await app.OnAction(UserAction.Translate);
        await BarReady(app,"需要核对");
        Click(BarAction(ui.Bar!,"保留原文"));
        Check(edit.Text==original && edit.SelectedText==chinese,"a changed version number pauses before writing");

        Reply(chinese,english);
        foreach (bool cancel in new[]{true,false})
        {
            var gate=host.ReleaseAnswer=new(TaskCreationOptions.RunContinuationsAsynchronously);
            int previous=host.ChatCount;
            var pending=app.OnAction(UserAction.Translate);
            await Until(()=>host.ChatCount>previous,()=>Describe(app));
            if (cancel) await app.OnAction(UserAction.Cancel);
            else edit.Select(0,2);
            gate.SetResult();
            await pending;
            host.ReleaseAnswer=null;
            Check(!ui.Busy && edit.Text==original && edit.SelectedText==(cancel ? chinese : "前文"),
                cancel ? "cancel leaves the original in place" : "a moved selection invalidates a delayed answer");
        }

        var connection=new Connection(Guid.NewGuid(),host.Address+"/translate",Exact:true);
        var api=new ModelConfig(Guid.NewGuid(),"独立翻译",connection.Id,Protocol.CustomTranslation,"")
        {
            AllowInput=true,Fields=new Mapping { Source="q", From="source", To="target", Result="/translatedText" }
        };
        var before=services.Options;
        await services.Settings.Save(before,before.SaveModel(api,connection));
        var pane=new ModelPane();
        string status="";
        pane.Init(services,Lane.Translation,s=>status=s);
        pane.Bilingual.IsChecked=false;
        pane.FromLanguage.SelectedValue="en";
        pane.ToLanguage.SelectedValue="ja";
        int chats=host.ChatCount;
        await pane.PreviewTest(s=>s.Contains("Hello, world!") && s.Contains(host.Address));
        Check(status.StartsWith("试跑通过",StringComparison.Ordinal) && status.Contains("こんにちは") &&
            services.Options.Translation.ChineseEnglish,"test an unsaved translation direction · "+status);
        Click(pane.SaveButton);
        await Until(()=>services.Options.Translation.To=="ja",()=>status);
        Select("Good morning!");
        await app.OnAction(UserAction.Translate);
        Check(edit.Text=="前文 おはようございます！ 尾段" && host.TranslationCount==2 && host.ChatCount==chats,
            "saved English to Japanese via the dedicated endpoint · "+Describe(app));
        await app.Last(true);
        Check(edit.Text=="前文 Good morning! 尾段","undo the dedicated translation");
        Select("Invalid");
        await app.OnAction(UserAction.Translate);
        Check(edit.SelectedText=="Invalid" && host.TranslationCount==3 && host.ChatCount==chats && !ui.Busy &&
            app.Windows.OfType<Notice>().Any(n=>n.Message.Contains("翻译失败")),"HTTP failure preserves the source without forwarding or retry");
    }
}
