using System.Windows;
using System.Runtime.InteropServices;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    [StructLayout(LayoutKind.Explicit,Size=40)]
    private struct TestKey
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Code;
        [FieldOffset(12)] public uint Flags;
    }
    [DllImport("user32.dll",EntryPoint="SendInput")]
    private static extern uint SendKeysToPrompt(uint count,TestKey[] keys,int size);

    [DllImport("user32.dll")] private static extern nint WindowFromPoint(System.Drawing.Point point);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags,uint x,uint y,uint data,nuint extra);

    // A routed click alone doesn't give the assistant foreground permission on Windows.
    // Only the visible button of this test process over the verified test host can be clicked.
    private static async Task PressToolbar(App app,string action)
    {
        var button=BarAction(app.Controller.Bar!,action);
        bool received=false;
        button.Click+=(_,_)=>received=true;
        await ClickToolbarElement(app,button);
        await Until(()=>received,()=>"controlled WPF button did not receive click");
    }

    private static async Task ClickToolbarElement(App app,FrameworkElement element,bool right=false)
    {
        var handle=((System.Windows.Interop.HwndSource)PresentationSource.FromVisual(element)).Handle;
        System.Drawing.Point point=default;
        // A popup may still be animating when WPF first reports it open.
        await Until(()=>
        {
            var center=element.PointToScreen(new System.Windows.Point(element.ActualWidth/2,element.ActualHeight/2));
            point=new System.Drawing.Point((int)center.X,(int)center.Y);
            return handle!=0 && WindowFromPoint(point)==handle;
        },()=>$"missed {element.GetType().Name} at {point}, HWND {handle:X}, hit {WindowFromPoint(point):X}");
        var saved=Forms.Cursor.Position;
        Check(app.Isolated && app.Controller.TestHost?.Invoke(Targets.Foreground)==true,"controlled toolbar hit test");
        try
        {
            Forms.Cursor.Position=point;
            await Until(()=>element.IsMouseOver,()=>$"hover {element.GetType().Name}, visible={element.IsVisible}, "+
                $"size={element.RenderSize}, target={point}, cursor={Forms.Cursor.Position}, {Describe(app)}");
            Check(Forms.Cursor.Position==point && WindowFromPoint(point)==handle,"controlled toolbar under pointer");
            bool released=false;
            void Released(object sender,System.Windows.Input.MouseButtonEventArgs e)=>released=true;
            element.PreviewMouseUp+=Released;
            mouse_event(right ? 8u : 2u,0,0,0,0);
            mouse_event(right ? 16u : 4u,0,0,0,0);
            await Until(()=>released,()=>"controlled element did not receive mouse up");
            element.PreviewMouseUp-=Released;
        }
        finally { if (Forms.Cursor.Position==point) Forms.Cursor.Position=saved; }
    }

    private static async Task<InputBar> StartEdit(App app,bool button=false)
    {
        if (button)
        {
            await BarReady(app,"快捷输入");
            await PressToolbar(app,"改写");
        }
        else await app.OnAction(UserAction.Edit);
        await BarReady(app,"改写要求");
        var bar=app.Controller.Bar!;
        await Until(()=>bar.Editor!.IsKeyboardFocused && Targets.Foreground==bar.Handle,()=>
            $"{Describe(app)} focused={bar.Editor?.IsKeyboardFocused} foreground={Targets.Foreground==bar.Handle}");
        return bar;
    }

    private static async Task KeyboardEdit(App app,string instruction,bool enter=false,bool views=false,bool button=false)
    {
        var bar=await StartEdit(app,button);
        if (views) Capture(bar,"requirement");
        bar.Editor!.Text=instruction;
        if (enter)
        {
            void Trace(object sender,System.Windows.Input.KeyEventArgs e)
            {
                if (e.Key==System.Windows.Input.Key.Enter || e.Key==System.Windows.Input.Key.ImeProcessed)
                    Console.WriteLine($"{e.RoutedEvent.Name} {e.Key} composition={bar.Composing} handled={e.Handled} active={bar.IsActive}");
            }
            bar.Editor.AddHandler(System.Windows.Input.Keyboard.PreviewKeyDownEvent,new System.Windows.Input.KeyEventHandler(Trace),true);
            bar.Editor.AddHandler(System.Windows.Input.Keyboard.PreviewKeyUpEvent,new System.Windows.Input.KeyEventHandler(Trace),true);
            Check(Targets.Foreground==bar.Handle && bar.Editor.IsKeyboardFocused,"Enter is sent only to the controlled prompt");
            Check(SendKeysToPrompt(2,[new() { Type=1,Code=13 },new() {Type=1,Code=13,Flags=2}],
                Marshal.SizeOf<TestKey>())==2,"controlled Enter sequence delivered");
        }
        else Click(BarAction(bar,"改写"));
    }

    private static async Task SpokenEdit(App app,Services services,Controlled host,SyntheticInput input,Forms.TextBox edit)
    {
        const string spoken="把周二改为周四，其余原样保留。";
        host.CustomTranscript=spoken;
        var speech=host.Speech(Protocol.CustomSpeech);
        var before=services.Options;
        string name=System.Diagnostics.Process.GetCurrentProcess().ProcessName.ToUpperInvariant();
        await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection) with
            { AppProjects=new() { [name]="示例" } });
        string original=edit.Text;
        edit.Select(3,0);
        await app.OnAction(UserAction.Edit);
        Check(!app.Controller.Busy && app.HasNotice && host.ChatCount==0 && edit.Focused,"I08 empty selection never reads a document");
        edit.Select(3,host.Example.Source.Length);
        app.ClearNotice();
        await BarReady(app,"快捷输入");
        var request=await StartEdit(app,true);
        Click(BarAction(request,"口述"));
        await Until(()=>input.Starts==1,()=>Describe(app));
        Check(edit.Focused && edit.SelectedText==host.Example.Source,"recording an instruction keeps the initial selection");
        await app.OnAction(UserAction.Dictate);
        await Until(()=>!app.Controller.Busy,()=>Describe(app));
        Check(edit.Text==original.Replace("周二","周四") && host.ChatCount==1,
            "I08 recognized instruction goes to the text service, never to the field "+Describe(app));
        Check(services.Options.Context(app.Controller.Location!.App).Project=="示例","host project binding");
        await app.Last(true);
        Check(edit.Text==original,"spoken edit undo");
    }

    private static async Task Rewrite(App app,Services services,Controlled host,Forms.TextBox edit,bool views)
    {
        var ui=app.Controller;
        int enter=0;
        edit.KeyDown+=(_,e)=> { if (e.KeyCode==Forms.Keys.Enter) enter++; };
        string original=edit.Text;
        await BarReady(app,"快捷输入");
        if (views) Capture(ui.Bar!,"toolbar");
        await KeyboardEdit(app,host.Example.Instruction,enter:true,views:views);
        await Until(()=>!ui.Busy,()=>$"{Describe(app)} enter={enter} edits={host.ChatCount} focus={edit.Focused}");
        Check(edit.Text==original.Replace("周二","周四") && host.ChatCount==1 && edit.Focused && enter==0,
            $"keyboard instruction replaces just one selection, no Enter reaches host {Describe(app)} enter={enter} edits={host.ChatCount} focus={edit.Focused}");
        Check(!app.Windows.OfType<DraftWindow>().Any(),"no draft opened by editing");
        await app.Last(false);
        await BarReady(app,"改写要求");
        Check(edit.SelectedText==host.Example.Output,"edit again binds the verified written span");
        Click(BarAction(ui.Bar!,"×"));
        await Until(()=>!ui.Busy && edit.Focused);
        Check(edit.SelectedText==host.Example.Output && host.ChatCount==1,"cancel restores original selection without generating");
        edit.Text=original;
        edit.Select(3,host.Example.Source.Length);
        await KeyboardEdit(app,host.Example.Instruction);
        await Until(()=>!ui.Busy,()=>Describe(app));
        await app.Last(true);
        Check(edit.Text==original,"precise native undo after model edit");
        const string source="请你先帮我把可能出错的原因都分析一下，先不要改代码。";
        const string before="请检查 v2.1 的登录流程。", after="最后列出复现步骤。";
        edit.Text=before+source+after;
        edit.Select(before.Length,source.Length);
        host.Example=(source,"精简，保留限制","分析可能的错误原因。");
        await KeyboardEdit(app,host.Example.Instruction);
        await BarReady(app,"需要核对");
        Check(edit.SelectedText==source && edit.Focused,"lost negation keeps source unchanged");
        if (views) Capture(ui.Bar!,"risk");
        Click(BarAction(ui.Bar!,"修改要求"));
        await BarReady(app,"改写要求");
        Check(ui.Bar!.Editor!.Text==host.Example.Instruction,"inline retry retains instruction");
        host.Example=(source,"精简，保留“不要”","分析可能的错误原因，不要改代码。");
        ui.Bar.Editor.Text=host.Example.Instruction;
        Click(BarAction(ui.Bar,"改写"));
        await Until(()=>!ui.Busy,()=>Describe(app));
        Check(edit.Text==before+host.Example.Output+after,"requested edit preserves both boundaries and negation");
        await app.Last(true);
        Check(edit.Text==before+source+after,"undo restored second selection");

        var grant=services.Options;
        await services.Settings.Save(grant,grant with {Preview=true});
        edit.Select(before.Length,source.Length);
        await KeyboardEdit(app,host.Example.Instruction);
        await BarReady(app,"写入前预览");
        Check(edit.SelectedText==source,"opted-in preview in original application");
        Click(BarAction(ui.Bar!,"保留原文"));
        await Until(()=>!ui.Busy);
        Check(edit.SelectedText==source,"preview cancel retains selection");

        int calls=host.ChatCount;
        var previousTitle=edit.FindForm()!.Text;
        var bar=await StartEdit(app,false);
        bar.Editor!.Text=host.Example.Instruction;
        edit.FindForm()!.Text="InputAssistant / 同一控件的另一会话";
        Click(BarAction(bar,"改写"));
        await Until(()=>!ui.Busy && edit.Focused,()=>Describe(app));
        Check(host.ChatCount==calls && edit.SelectedText==source,
            "same field with identical text in another document is not sent to the model");
        edit.FindForm()!.Text=previousTitle;
        await BarReady(app,"快捷输入");
        host.ReleaseAnswer=new(TaskCreationOptions.RunContinuationsAsynchronously);
        await KeyboardEdit(app,host.Example.Instruction);
        await Until(()=>host.ChatCount>calls,()=>Describe(app));
        using var other=new Forms.TextBox { Text=edit.Text };
        edit.Parent!.Controls.Add(other);
        other.Select(before.Length,source.Length);
        other.Focus();
        await Until(()=>!ui.Busy,()=>Describe(app));
        host.ReleaseAnswer.TrySetResult();
        Check(other.Focused && edit.Text==other.Text && other.Text==before+source+after,"late result discarded on same-window field change");
    }
}
