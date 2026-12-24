using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms = System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static int Workflow(string[] args)
    {
        var dir = Path.Combine(Path.GetTempPath(), "InputAssistant-" + Guid.NewGuid().ToString("N"));
        var input = new SyntheticInput();
        var services = new Services(dir) { Input = input };
        var app = new App { CreateServices = () => services, Isolated = true };
        app.InitializeComponent();
        int status = 2;
        app.Startup += async (_,_) =>
        {
            try
            {
                await app.Ready.Task;
                using var form = new Forms.Form { Text = "InputAssistant 临时语义测试", Width = 580, Height = 200,
                    StartPosition = Forms.FormStartPosition.CenterScreen };
                const string scope = "项目暂定周二交付 v2.1。";
                var edit = new Forms.TextBox { Text = "前文 " + scope + " 尾段", Multiline = true, Dock = Forms.DockStyle.Fill,
                    Font = new Font("Microsoft YaHei UI",16) };
                form.Controls.Add(edit);
                string original = edit.Text;
                await using var controlled = await Controlled.Start();
                if (args.Contains("--gallery"))
                {
                    await Gallery(services, controlled, args);
                    status = 0;
                    return;
                }
                var c = new Connection(Guid.NewGuid(), controlled.Address + "/group/v1");
                var model = new ModelConfig(Guid.NewGuid(), "本机测试", c.Id, Protocol.Chat, "controlled")
                    { AllowInput=true, AllowTranscript=true };
                var before = services.Options;
                await services.Settings.Save(before, before.SaveModel(model,c));
                if (args.Contains("--code-editor"))
                {
                    controlled.Example=("code-sample","把code-sample改为code-result","code-result");
                    status=await CodeCheck((handle,provider)=>ExerciseEditor(app,services,controlled,input,
                        "scope-A "," scope-B",()=>provider.DocumentRange.GetText(96).TrimEnd('\r','\n'),h=>h==handle));
                    return;
                }
                if (args.Contains("--word") || args.Contains("--note"))
                {
                    await DocumentWorkflow(app,services,controlled,input,args.Contains("--word"),args.Contains("--translation"));
                    status=0;
                    return;
                }
                if (args.Contains("--body"))
                {
                    var speech = controlled.Speech(Protocol.CustomSpeech);
                    before = services.Options;
                    await services.Settings.Save(before, before.SaveModel(speech.Model, speech.Connection) with
                        { Preview = false, CleanSpeech = false });
                    app.OpenDraft();
                    var panel = (DraftWindow)app.MainWindow;
                    Check(panel.Dictate.IsVisible && !panel.Requirements.IsVisible, "empty draft actions");
                    await Until(() => panel.IsActive);
                    Check(panel.Body.IsKeyboardFocused, "the new draft receives keyboard input immediately");
                    var typing = new System.Windows.Input.TextComposition(System.Windows.Input.InputManager.Current,
                        System.Windows.Input.Keyboard.FocusedElement, "直接输入中文");
                    System.Windows.Input.TextCompositionManager.StartComposition(typing);
                    Check(panel.Body.Text == "直接输入中文" && panel.Body.IsKeyboardFocused && panel.Instruction.IsVisible &&
                          panel.CopyButton.IsVisible && !panel.InputActions.IsVisible,
                        "Chinese composition fills the body and keeps focus");
                    panel.Body.Clear();
                    Check(panel.Body.IsKeyboardFocused && panel.Dictate.IsVisible && !panel.CopyButton.IsVisible,
                        "clearing the draft keeps the editor focused");
                    Click(panel.Dictate);
                    await input.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Check(panel.Body.IsReadOnly && !panel.PasteButton.IsEnabled, "protect the voice destination");
                    Click(panel.Dictate);
                    await Until(() => !panel.Busy);
                    Check(panel.Body.Text == Controlled.Phrase && panel.Instruction.Text == "" && controlled.ChatCount == 0,
                        "standalone dictation fills the body only");
                    Check(panel.Replay.IsVisible && panel.CopyButton.IsVisible && !panel.Dictate.IsVisible,
                        "preview and replay without an external target");
                    status = 0;
                    return;
                }
                if (args.Contains("--profiles"))
                {
                    controlled.RequireTrialKey = true;
                    var snapshot = services.Options;
                    string note = "";
                    var pane = new ModelPane();
                    pane.Init(services,Lane.Text,x=>note=x);
                    pane.Authentication.SelectedIndex = (int)Auth.Bearer;
                    pane.Secret.Password = "synthetic-trial";
                    pane.InputPermission.IsChecked = true;
                    await pane.PreviewTest(message => message.Contains(controlled.Address) && !message.Contains("synthetic-trial"));
                    Check(note.StartsWith("试跑通过",StringComparison.Ordinal) && controlled.ChatCount==1,
                        "B01 draft connection with transient key · "+note);
                    pane.Address.Text += "/changed";
                    Check(pane.Secret.Password.Length==0 && pane.InputPermission.IsChecked!=true,
                        "B09 address reset cleared trial permission and secret");
                    var speech = controlled.Speech(Protocol.CustomSpeech);
                    var audio = new ModelPane();
                    audio.Init(services,Lane.Speech,x=>note=x);
                    audio.Address.Text = speech.Endpoint!.AbsoluteUri;
                    audio.Model.Text = speech.Model.Model;
                    audio.Map.Text = System.Text.Json.JsonSerializer.Serialize(speech.Model.Fields);
                    audio.InputPermission.IsChecked = true;
                    await audio.PreviewTest(message => message.Contains(controlled.Address));
                    Check(note.Contains("试跑通过") && note.Contains("蓝图") && ReferenceEquals(snapshot,services.Options),
                        "B01 speech trial with no mic, active profiles unchanged · "+note);
                    controlled.RequireTrialKey=false;
                    var translation=new ModelPane();
                    translation.Init(services,Lane.Translation,x=>note=x);
                    var draft=snapshot.Translation with {Guidance="语气正式。"};
                    translation.Guidance.Text=draft.Guidance;
                    controlled.Example=(draft.Sample(),new TranslationJob(draft.Sample(),draft).Instruction,"Hello, world!");
                    await translation.PreviewTest(message=>message.Contains(draft.Sample()));
                    Check(note.Contains("试跑通过") && note.Contains("Hello, world!") && controlled.ChatCount==2,
                        "translation trial uses the active editor and unsaved guidance · "+note);
                    translation.Route.SelectedIndex=1;
                    translation.PresetBox.SelectedItem=translation.PresetBox.Items.Cast<Adapters.Preset>()
                        .Single(p=>p.Protocol==Protocol.CustomTranslation);
                    translation.Address.Text=controlled.Address+"/translate";
                    translation.InputPermission.IsChecked=true;
                    await translation.PreviewTest(message=>message.Contains(controlled.Address+"/translate"));
                    Check(note.Contains("试跑通过") && note.Contains("Hello, world!") && controlled.TranslationCount==1 &&
                        ReferenceEquals(snapshot,services.Options),"draft custom translation uses the default JSON mapping · "+note);
                    status=0;
                    return;
                }
                if (args.Contains("--web"))
                {
                    Console.WriteLine("READY");
                    await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(7));
                    var title = new System.Text.StringBuilder(160);
                    GetWindowTextW(Targets.Foreground,title,title.Capacity);
                    if (!title.ToString().Contains("InputAssistant 临时测试",StringComparison.Ordinal))
                    {
                        var top=System.Windows.Automation.AutomationElement.FromHandle(Targets.Foreground);
                        Console.WriteLine("Actual foreground "+System.Diagnostics.Process.GetProcessById(top.Current.ProcessId).ProcessName);
                        throw new InvalidOperationException("Controlled browser lost focus");
                    }
                    var webTop=Targets.Foreground;
                    app.Controller.TestHost=h=>h==webTop;
                    app.Controller.Refresh();
                    bool pinyin=args.Contains("--pinyin");
                    if (pinyin && !args.Contains("--inline"))
                    {
                        await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,
                            new(ScopeKind.Global,""),"zi") { Value="未上屏时不应出现" });
                        await Pinyin(app,webTop);
                        status=0;
                        return;
                    }
                    if (args.Contains("--inline"))
                    {
                        bool lines=args.Contains("--lines");
                        await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,
                            new(ScopeKind.Global,""),"通过") { Value=lines ? "已审阅，\r\n同意。" : "已审阅，同意。" });
                        using var probe=new FieldEvents();
                        FieldChange changes=FieldChange.None;
                        probe.Changed+=change=>changes|=change;
                        await BarReady(app,"快捷输入");
                        using var ordering=args.Contains("--paragraph") && !pinyin ? new Targets() : null;
                        if (ordering!=null) await ordering.ProbeAsync();
                        if (pinyin) await Pinyin(app,webTop,snippet:true);
                        else Console.WriteLine("TYPE");
                        try { await BarReady(app,"常用语候选"); }
                        finally { Console.WriteLine("Web events "+changes); }
                        if (ordering!=null)
                        {
                            // Reproduce a caret event followed by text, then a duplicate text event.
                            await ordering.ProbeAsync(caretEvent:true);
                            var typed=await ordering.ProbeAsync(_=>2);
                            var repeat=await ordering.ProbeAsync(_=>2);
                            Check(typed is { Tail:"通过" } && (typed.Advance??typed.Tail.Length)==2 && repeat?.Advance==0,
                                $"late text counted once (advance {typed?.Advance}, repeat {repeat?.Advance})");
                        }
                        if (args.Contains("--candidate-key")) await CandidateKey(app);
                        else if (args.Contains("--paragraph"))
                        {
                            await PressToolbar(app,"已审阅");
                            await Until(()=>!app.Controller.Busy,()=>Describe(app));
                        }
                        else await app.OnAction(UserAction.AcceptSnippet);
                        string? notice=app.Windows.OfType<Notice>().FirstOrDefault()?.Message;
                        Console.WriteLine("Fill "+notice+" "+app.Controller.TargetAccess.LastMismatch);
                        if (lines)
                            Check(notice?.Contains(args.Contains("--single") ? "单行" : "临时粘贴")==true,
                                "multi-line refused before selection");
                        else
                        {
                            await app.Last(true);
                            Console.WriteLine("Undo "+app.Windows.OfType<Notice>().FirstOrDefault()?.Message+" "+
                                app.Controller.TargetAccess.LastMismatch);
                        }
                        status=0;
                        return;
                    }
                    if (args.Contains("--voice"))
                    {
                        var speech=controlled.Speech(Protocol.CustomSpeech);
                        before=services.Options;
                        await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection));
                        await Say(app,input);
                        await Until(()=>!app.Controller.Busy,()=>Describe(app));
                        Console.WriteLine("Voice "+Describe(app));
                        await app.Last(true);
                        status=0;
                        return;
                    }
                    if (args.Contains("--translation")) await TranslateSelection(app,services,controlled);
                    else
                    {
                        await KeyboardEdit(app,controlled.Example.Instruction,enter:true,button:true);
                        await Until(()=>!app.Controller.Busy,()=>Describe(app));
                        Console.WriteLine("Edit "+Describe(app));
                    }
                    await app.Last(true);
                    status=0;
                    return;
                }
                form.Show();
                form.Activate();
                edit.Focus();
                await Until(() => Targets.Foreground == form.Handle && edit.Focused, () =>
                    $"test host={form.Handle:X}, foreground={Targets.Foreground:X}, edit focused={edit.Focused}");
                edit.Select(3,scope.Length);
                app.Controller.TestHost=h=>h==form.Handle;
                app.Controller.Refresh();
                if (args.Contains("--translation"))
                {
                    await CheckTranslation(app,services,controlled,edit);
                    status=0;
                    return;
                }
                if (args.Contains("--toolbar"))
                {
                    await CheckToolbar(app,services,edit,args.Contains("--views"));
                    status=0;
                    return;
                }
                if (args.Contains("--begin"))
                {
                    await BarReady(app,"快捷输入");
                    // Closing a popup dispatches window messages before Close returns.
                    // Reproduce the focus handler cancelling the pending operation there.
                    app.Controller.Bar!.Closing+=(_,_)=>app.Controller.Cancel();
                    await app.OnAction(UserAction.Edit);
                    Check(!app.Controller.Busy && controlled.ChatCount==0 && edit.Text==original,
                        "cancellation during toolbar close leaves no pending operation");
                    await BarReady(app,"快捷输入");
                    var request=await StartEdit(app,true);
                    Click(BarAction(request,"×"));
                    await Until(()=>!app.Controller.Busy && edit.Focused);
                    Check(edit.SelectedText==scope,"next toolbar action still owns the correct selection");
                    status=0;
                    return;
                }
                if (args.Contains("--sequence"))
                {
                    await Sequence(app,services,controlled,input,edit,args.Contains("--views"));
                    status=0;
                    return;
                }
                if (args.Contains("--inline"))
                {
                    await Inline(app,services,edit);
                    Check(controlled.ChatCount==0,"snippets never request a model");
                    status=0;
                    return;
                }
                if (args.Contains("--requirement"))
                {
                    await SpokenEdit(app,services,controlled,input,edit);
                    status=0;
                    return;
                }
                if (args.Contains("--privacy"))
                {
                    await CheckBoundaries(services,app,controlled,scope);
                    Check(original==edit.Text,"D04 no host mutation");
                    status=0;
                    return;
                }
                if (args.Contains("--learning"))
                {
                    before=services.Options;
                    await services.Settings.Save(before,before with {Project="样例项目",Learn=true});
                    for (int trial=1;trial<=2;trial++)
                    {
                        edit.Text=trial==1 ? "请打开蓝图软件" : "更新蓝图软件配置";
                        edit.SelectAll();
                        controlled.Example=(edit.Text,"把蓝图软件改为蓝途软件",edit.Text.Replace("图","途"));
                        await KeyboardEdit(app,controlled.Example.Instruction);
                        await Until(()=>!app.Controller.Busy && services.Book.All.Any(x=>x.Evidence.Length==trial),
                            ()=>Describe(app));
                        Check(edit.Text==controlled.Example.Output,"M06 explicit typed correction "+trial);
                    }
                    var term=services.Book.All.Single();
                    Check(term.State==EntryState.Active && term.Key=="蓝途软件", "M06 promoted after two confirmed writes");
                    await app.Last(true);
                    Check(services.Book.All.Single().State==EntryState.Observing,"M11 undo removed second vote");
                    if (args.Contains("--views"))
                    {
                        var memory=new MemoryWindow(services,"dotnet");
                        memory.Show();
                        memory.List.SelectedIndex=0;
                        Capture(memory,"memory");
                        memory.Close();
                    }
                    status=0;
                    return;
                }
                if (args.Contains("--voice"))
                {
                    await Voice(app,services,controlled,input,edit);
                    status = 0;
                    return;
                }
                await Rewrite(app,services,controlled,edit,args.Contains("--views"));
                status = 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); status = 1; }
            finally { app.Shutdown(); }
        };
        app.Run();
        if (File.Exists(Path.Combine(dir,"workspace.db"))) File.Delete(Path.Combine(dir,"workspace.db"));
        if (Directory.Exists(dir)) Directory.Delete(dir);
        return status;
    }

    private static void Click(System.Windows.Controls.Button b) =>
        b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));

    private static async Task Until(Func<bool> test, Func<string>? diagnostic = null)
    {
        var limit = DateTime.UtcNow.AddSeconds(6);
        while (!test() && DateTime.UtcNow < limit) await Task.Delay(25);
        if (!test()) throw new TimeoutException("Controlled host did not reach expected UI state. " + diagnostic?.Invoke());
    }

    private static void Capture(Window window, string name)
    {
        window.UpdateLayout();
        CaptureVisual((FrameworkElement)VisualTreeHelper.GetChild(window,0), name);
    }

    private static void CaptureVisual(FrameworkElement view, string name)
    {
        var bitmapSize = view.RenderSize;
        var dpi = VisualTreeHelper.GetDpi(view);
        var bmp = new RenderTargetBitmap((int)Math.Round(bitmapSize.Width * dpi.DpiScaleX),
            (int)Math.Round(bitmapSize.Height * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        bmp.Render(view);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(bmp));
        Directory.CreateDirectory("tmp/dev/views");
        using var stream = File.Create("tmp/dev/views/" + name + ".png");
        png.Save(stream);
    }
}
