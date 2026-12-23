using System.Windows;
using System.Windows.Input;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task Sequence(App app,Services services,Controlled host,SyntheticInput input,Forms.TextBox edit,bool views)
    {
        const string dictated="明天下午三点开会，材料我来发。";
        const string clause="材料我来发。",edited="材料由我发出。",name="通过",phrase="已审阅，同意按此方案推进。";
        const string prefix="大家好，",suffix="谢谢。";
        edit.Text=prefix+suffix;
        edit.Select(prefix.Length,0);
        var speech=host.Speech(Protocol.CustomSpeech);
        var prefs=services.Options;
        await services.Settings.Save(prefs,prefs.SaveModel(speech.Model,speech.Connection));
        await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,new(ScopeKind.Global,""),name){Value=phrase});
        var ui=app.Controller;
        host.CustomTranscript="嗯，"+dictated;
        host.Example=(host.CustomTranscript,"",dictated);
        await BarReady(app,"快捷输入");
        Check(edit.Focused && edit.SelectionStart==prefix.Length && edit.SelectionLength==0,
            $"starting caret between neighbors at {edit.SelectionStart}, expected {prefix.Length}");
        await Say(app,input);
        await Until(()=>!ui.Busy,()=>Describe(app));
        Check(edit.Text==prefix+dictated+suffix && edit.Focused,
            $"D cleaned speech lands between both neighbors, offset={edit.SelectionStart} focus={edit.Focused} "+
            $"calls={host.ChatCount} interrupted={ui.LastInterruption} {Describe(app)}");
        if (views && app.Windows.OfType<Notice>().FirstOrDefault() is { } notice) Capture(notice,"written");
        host.CustomTranscript="改成正式一点的表达";
        host.Example=(clause,host.CustomTranscript,edited);
        edit.Select(prefix.Length+dictated.Length-clause.Length,clause.Length);
        var request=await StartEdit(app);
        var box=request.Editor!;
        var composition=new TextComposition(InputManager.Current,box,"组词",TextCompositionAutoComplete.Off);
        TextCompositionManager.StartComposition(composition);
        Check(request.Composing,"synthetic input method composition starts");
        foreach (var routed in new[] {Keyboard.PreviewKeyDownEvent,Keyboard.PreviewKeyUpEvent})
        {
            var key=new System.Windows.Input.KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(box),Environment.TickCount,Key.Enter)
                { RoutedEvent=routed };
            box.RaiseEvent(key);
            Check(!key.Handled,"composition owns Enter");
        }
        TextCompositionManager.CompleteComposition(composition);
        Check(!request.Composing && box.IsKeyboardFocused && host.ChatCount==1,"composition ends without generating");
        box.Clear();
        await app.OnAction(UserAction.Dictate);
        await Until(()=>input.Starts==2,()=>Describe(app));
        await app.OnAction(UserAction.Dictate);
        await Until(()=>!ui.Busy,()=>Describe(app));
        string combined=prefix+dictated.Replace(clause,edited)+suffix;
        Check(edit.Text==combined && edit.Focused,"E then D sends a spoken instruction and replaces only the selected clause");
        const string translated="I will send the materials.";
        host.Example=(edited,new TranslationJob(edited,services.Options.Translation).Instruction,translated);
        edit.Select(combined.Length-suffix.Length-edited.Length,edited.Length);
        await app.OnAction(UserAction.Translate);
        combined=combined.Replace(edited,translated);
        Check(edit.Text==combined && edit.Focused,"translate the edited clause and keep the same input position");
        edit.SelectedText=name;
        await BarReady(app,"常用语候选");
        if (views) Capture(ui.Bar!,"suggestion");
        Click(BarAction(ui.Bar!,"已审阅"));
        await Until(()=>!ui.Busy);
        Check(edit.Text==combined.Insert(combined.Length-suffix.Length,phrase),"inline name replaced in the same field");
        await app.Last(true);
        Check(edit.Text==combined.Insert(combined.Length-suffix.Length,name) && host.ChatCount==3 &&
              !app.Windows.OfType<DraftWindow>().Any(),"undo restores the name without undoing dictation, edit or translation");
    }
}
