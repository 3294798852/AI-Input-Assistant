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
                var model = new ModelConfig(Guid.NewGuid(), "本机测试", c.Id, Protocol.Chat, "controlled") { AllowInput = true };
                var before = services.Options;
                await services.Settings.Save(before, before.SaveModel(model,c));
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
                          panel.CopyButton.IsVisible && !panel.Write.IsVisible && !panel.InputActions.IsVisible,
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
                    Check(panel.Replay.IsVisible && panel.CopyButton.IsVisible && !panel.Write.IsVisible && !panel.Dictate.IsVisible,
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
                    if (args.Contains("--inline"))
                    {
                        await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,
                            new(ScopeKind.Global,""),"通过") { Value="已审阅，同意。" });
                        using var probe=new FieldEvents();
                        FieldChange changes=FieldChange.None;
                        probe.Changed+=change=>changes|=change;
                        await BarReady(app,"快捷输入");
                        Console.WriteLine("TYPE");
                        try { await BarReady(app,"常用语候选"); }
                        finally { Console.WriteLine("Web events "+changes); }
                        await app.OnAction(UserAction.AcceptSnippet);
                        Console.WriteLine("Fill "+app.Windows.OfType<Notice>().FirstOrDefault()?.Message);
                        await app.Last(true);
                        Console.WriteLine("Undo "+app.Windows.OfType<Notice>().FirstOrDefault()?.Message);
                        status=0;
                        return;
                    }
                    if (args.Contains("--voice"))
                    {
                        var speech=controlled.Speech(Protocol.CustomSpeech);
                        before=services.Options;
                        await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection));
                        await app.OnAction(UserAction.Dictate);
                        await input.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                        await app.OnAction(UserAction.Dictate);
                        await Until(()=>app.MainWindow is DraftWindow { IsVisible:true });
                    }
                    else await app.OnAction(UserAction.Edit);
                    var web=(DraftWindow)app.MainWindow;
                    if (!args.Contains("--voice"))
                    {
                        Check(web.Body.Text==scope,"web selected source");
                        web.Instruction.Text="把周二改为周四，其余原样保留。";
                        Click(web.Generate);
                        await Until(()=>!web.Busy);
                        Check(web.Body.Text==scope.Replace("周二","周四"),"web reviewed draft");
                    }
                    else Check(web.Body.Text==Controlled.Phrase,"web spoken draft");
                    Click(web.Write);
                    await Until(()=>!web.Busy);
                    Check(!web.IsVisible,"web write verified"+(web.IsVisible ? " · "+web.Status.Text : ""));
                    await app.Last(true);
                    status=0;
                    return;
                }
                form.Show();
                form.Activate();
                edit.Focus();
                edit.Select(3,scope.Length);
                await Until(() => Targets.Foreground == form.Handle && edit.Focused, () =>
                    $"test host={form.Handle:X}, foreground={Targets.Foreground:X}, edit focused={edit.Focused}");
                app.Controller.TestHost=h=>h==form.Handle;
                app.Controller.Refresh();
                if (args.Contains("--inline"))
                {
                    await Inline(app,services,edit);
                    Check(controlled.ChatCount==0,"snippets never request a model");
                    status=0;
                    return;
                }
                if (args.Contains("--requirement"))
                {
                    const string spoken = "把周二改为周四，其余原样保留。";
                    controlled.CustomTranscript = spoken;
                    var speech = controlled.Speech(Protocol.CustomSpeech);
                    before = services.Options;
                    string name = System.Diagnostics.Process.GetCurrentProcess().ProcessName.ToUpperInvariant();
                    await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection) with
                        { AppProjects = new() { [name]="示例" } });
                    edit.Select(3,0);
                    await app.OnAction(UserAction.Edit);
                    var panel = (DraftWindow)app.MainWindow;
                    Check(panel.Body.Text.Length==0, "I08 no text taken at caret");
                    panel.Body.Text=scope;
                    await Until(()=>panel.IsActive);
                    Click(panel.Speak);
                    await input.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    Click(panel.Speak);
                    await Until(()=>!panel.Busy);
                    Check(panel.Instruction.Text==spoken && panel.Body.Text==scope && controlled.ChatCount==0,
                        "I08 spoken instruction awaits explicit generation");
                    Click(panel.Generate);
                    await Until(()=>!panel.Busy);
                    Check(panel.Body.Text==scope.Replace("周二","周四") && controlled.ChatCount==1 && original==edit.Text,
                        "I08 same request as keyboard, no host edit before confirmation");
                    Check((string)panel.Book.Content=="记忆 · 示例","application binding");
                    panel.BindTarget(Target.NoTarget("位置变化"));
                    Check((string)panel.Book.Content=="我的记忆" && !panel.Write.IsEnabled,
                        "new target refreshes the project while preserving draft");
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
                        await app.OnAction(UserAction.Edit);
                        var panel=(DraftWindow)app.MainWindow;
                        await Until(()=>panel.IsActive);
                        panel.Body.Focus();
                        panel.Body.Select(panel.Body.Text.IndexOf('图'),1);
                        var composition=new System.Windows.Input.TextComposition(
                            System.Windows.Input.InputManager.Current,panel.Body,"途");
                        System.Windows.Input.TextCompositionManager.StartComposition(composition);
                        Check(panel.Body.Text.Contains("蓝途软件",StringComparison.Ordinal),"M06 WPF text composition "+trial);
                        Click(panel.Write);
                        await Until(()=>!panel.Busy && services.Book.All.Any(x=>x.Evidence.Length==trial));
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
                    var speech = controlled.Speech(Protocol.CustomSpeech);
                    before = services.Options;
                    await services.Settings.Save(before,before.SaveModel(speech.Model,speech.Connection));
                    edit.Select(3,0);
                    await app.OnAction(UserAction.Dictate);
                    await input.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
                    await app.OnAction(UserAction.Dictate);
                    await Until(() => app.MainWindow is DraftWindow { IsVisible: true });
                    var voice = (DraftWindow)app.MainWindow;
                    Check(voice.Body.Text == Controlled.Phrase && controlled.ChatCount == 0, "V01 no unnecessary generation");
                    Click(voice.Write);
                    await Until(() => !voice.Busy);
                    Check(edit.Text == original.Insert(3, Controlled.Phrase), "V02 audio including tail into real field");
                    status = 0;
                    return;
                }
                await app.OnAction(UserAction.Edit);
                var window = (DraftWindow)app.MainWindow!;
                Check(window.Body.Text == scope, "W04 scoped text");
                window.Instruction.Text = "把周二改为周四，其余原样保留。";
                Click(window.Generate);
                await Until(() => !window.Busy);
                Check(window.Body.Text == scope.Replace("周二","周四") && controlled.ChatCount == 1, "I07 controlled HTTP edit");
                Check(window.Alert.IsVisible, "review date before commit");
                if (args.Contains("--views"))
                {
                    Capture(window, "draft");
                    var settings = new SettingsWindow(services);
                    settings.Show();
                    Capture(settings,"profiles");
                    settings.Close();
                    window.Activate();
                }
                Click(window.Write);
                await Until(() => !window.Busy);
                Check(edit.Text == original.Replace("周二","周四") && !window.IsVisible, "panel to native write");
                await app.Last(true);
                Check(original == edit.Text, "precise native undo after model edit");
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
