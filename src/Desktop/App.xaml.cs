using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using InputAssistant.Core;
using InputAssistant.Windows;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace InputAssistant.Desktop;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? secondLaunch;
    private Forms.NotifyIcon? tray;
    private readonly Appearance appearance=new();
    internal FloatingLayout Floats { get; }=new();
    internal Forms.ToolStripMenuItem ShowToolbarItem { get; }=new("显示快捷浮条");
    private Forms.ToolStripItem? recover;
    internal void RecoveryAvailable(bool available)
    {
        if (recover!=null) recover.Available=available;
    }
    private Hotkeys hotkeys = null!;
    private Targets targets = null!;
    private DraftWindow? draft;
    private Notice? notice;
    private bool acquiring;
    private Task settlement = Task.CompletedTask;
    private Guid? lastProof;
    private IDisposable? observation;
    private int watchVersion;
    private Services services = null!;
    private string? smokeFolder;
    private SettingsWindow? settings;
    internal InputController Controller { get; private set; } = null!;
    internal bool Isolated { get; init; }
    internal bool HasNotice => notice!=null;
    internal void ClearNotice() => notice?.Close();
    internal bool DigitAvailable(int digit) => hotkeys.Available((uint)('0'+digit));
    internal bool ShortcutAvailable(char key) => hotkeys.Available(key);
    internal string KeyWarning { get; private set; } = "";
    internal Func<Services> CreateServices { get; init; } = () => new Services();
    internal TaskCompletionSource Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (Array.Exists(e.Args, x => x == "--smoke"))
            smokeFolder = Path.Combine(Path.GetTempPath(), "InputAssistant-smoke-" + Guid.NewGuid().ToString("N"));
        if (!Isolated && smokeFolder==null)
        {
            instance = new Mutex(false, @"Local\InputAssistant.x64", out var first);
            activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\InputAssistant.Open");
            if (!first) { activate.Set(); Shutdown(); return; }
        }
        services = smokeFolder == null ? CreateServices() : new Services(smokeFolder);
        try { await services.Settings.Load(); await services.Book.Load(); await services.Book.Expire(); }
        catch (AssistantException error)
        {
            MessageBox.Show(error.Message, "输入助手", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
            return;
        }
        appearance.Apply(services.Options);
        SystemEvents.UserPreferenceChanged+=OnPreferenceChanged;
        targets = new();
        hotkeys = new();
        var menu = new Forms.ContextMenuStrip();
        recover=menu.Items.Add("取回上次听写",null,(_,_)=>Controller.ArmRecovery());
        recover.Available=false;
        menu.Items.Add("常用语", null, (_, _) => OpenMemory(snippets:true));
        menu.Items.Add("我的记忆", null, (_, _) => OpenMemory());
        menu.Items.Add("模型与输入设置", null, (_, _) => OpenSettings());
        ShowToolbarItem.Checked=services.Options.ShowToolbar;
        ShowToolbarItem.Click+=async (_,_)=>await SetToolbar(visible:!services.Options.ShowToolbar);
        menu.Items.Add(ShowToolbarItem);
        menu.Items.Add("临时草稿", null, (_, _) => OpenDraft());
        menu.Items.Add("退出", null, (_, _) => Shutdown());
        tray = new Forms.NotifyIcon
        {
            Text = "AI 输入助手",
            Icon = new System.Drawing.Icon(typeof(App), "App.ico"), ContextMenuStrip = menu, Visible = true
        };
        tray.DoubleClick += (_, _) => OpenSettings();
        if (activate!=null) secondLaunch = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => Dispatcher.InvokeAsync(() => OpenSettings()), null, Timeout.Infinite, false);
        SystemEvents.SessionSwitch += OnSwitch;
        Controller=new InputController(this,services,targets,hotkeys);
        hotkeys.Triggered += async (action,slot) => await OnAction(action,slot);
        RegisterKeys(services.Options);
        services.Book.Changed += Controller.MemoryChanged;
        services.Settings.Changed += (before, next) =>
        {
            ShowToolbarItem.Checked=next.ShowToolbar;
            if (before.ShowToolbar && !next.ShowToolbar)
            {
                notice?.Dismiss();
                if (Controller.Bar!=null) Controller.Cancel();
            }
            if (before.ToolbarTheme!=next.ToolbarTheme || before.ToolbarSize!=next.ToolbarSize ||
                before.ToolbarIconsOnly!=next.ToolbarIconsOnly) appearance.Apply(next);
            if (before with { ToolbarTheme=next.ToolbarTheme, ShowToolbar=next.ShowToolbar,
                    ToolbarSize=next.ToolbarSize, ToolbarIconsOnly=next.ToolbarIconsOnly } == next)
            {
                if (before.ShowToolbar!=next.ShowToolbar) Controller.Refresh();
                return;
            }
            StopObserving();
            if (before.Recognizer != next.Recognizer || before.Offline != next.Offline ||
                before.Project != next.Project || before.ShareMemory != next.ShareMemory || before.Models != next.Models)
                CancelListening();
            if (before.EditKey != next.EditKey || before.SpeakKey != next.SpeakKey || before.SnippetKey!=next.SnippetKey ||
                before.TranslateKey!=next.TranslateKey || KeyWarning.Length>0)
                RegisterKeys(next);
            Controller.Update();
        };
        if (smokeFolder != null)
        {
            OpenDraft();
            var check = new SettingsWindow(services);
            check.Show();
            check.Close();
            var manager=new MemoryWindow(services,"",snippets:true);
            manager.Show();
            manager.Close();
            _ = Dispatcher.InvokeAsync(Shutdown, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else if (!Isolated && !services.Options.InlineIntroduced) IntroduceInline();
        Ready.TrySetResult();
    }

    private void IntroduceInline()
    {
        async void Choose(bool preview)
        {
            ClearNotice();
            var before=services.Options;
            try { await services.Settings.Save(before,before with {Preview=preview,InlineIntroduced=true}); }
            catch (AssistantException e) { Notify(e.Message); }
        }
        string previous=services.Options.Preview ? "每次预览" : "直接写入";
        ShowNotice($"听写、改写和翻译在原处完成。当前为{previous}。短名在本机匹配，可在「输入与快捷键」关闭。",0,
            ("直接写入",()=>Choose(false)),("每次预览",()=>Choose(true)));
    }

    private void RegisterKeys(Preferences prefs)
    {
        if (Isolated || smokeFolder!=null) return;
        (UserAction Action,char? Key,string Name)[] actions=[
            (UserAction.Dictate,prefs.SpeakKey,"听写"),(UserAction.Edit,prefs.EditKey,"改写"),
            (UserAction.Translate,prefs.TranslateKey,"翻译"),(UserAction.Snippet,prefs.SnippetKey,"常用语")];
        // Release changed bindings first so exchanging two letters also works.
        foreach (var (action,key,_) in actions)
            if (hotkeys.AssignedLetter(action)!=key) hotkeys.Unregister(action);
        var ready=new System.Collections.Generic.List<string>();
        var blocked=new System.Collections.Generic.List<string>();
        foreach (var (action,key,name) in actions)
        {
            if (key is char letter && hotkeys.Register(action,letter)) ready.Add($"{letter} {name}");
            else blocked.Add(key==null ? name : $"{name} Ctrl+Alt+{key}");
        }
        tray!.Text="AI 输入助手"+(ready.Count==0 ? "" : " · Ctrl+Alt+"+string.Join(" / ",ready));
        var warning=blocked.Count==0 ? "" : string.Join("、",blocked)+" 未注册，请在「输入与快捷键」中另选快捷键。";
        if (warning.Length>0 && KeyWarning!=warning) Notify(warning);
        KeyWarning=warning;
    }

    internal void OpenSettings(Lane? lane = null)
    {
        StopObserving();
        CancelListening();
        if (settings==null)
        {
            settings=new SettingsWindow(services,lane ?? Lane.Text);
            settings.Closed+=(_,_)=>settings=null;
        }
        else if (lane!=null) settings.SelectLane(lane.Value);
        settings.Present();
    }

    internal async Task OnAction(UserAction action,int slot=0,bool fromKey=true)
    {
        StopObserving();
        if (action == UserAction.Cancel) { CancelListening(); Controller.Cancel(); return; }
        if (listening != null)
        {
            if (action == UserAction.Dictate && !held.IsEnabled) StopListening();
            return;
        }
        if (acquiring || settings?.IsForeground==true || memory?.IsForeground==true) return;
        if (draft is { IsForeground: true })
        {
            if (action==UserAction.Dictate) SpeakDraft(draft.Empty ? VoiceUse.DraftBody : VoiceUse.DraftRequirement,fromKey);
            return;
        }
        if (Controller.Busy)
        {
            if (action==UserAction.Dictate) await Controller.SpeakInstruction(fromKey);
            return;
        }
        if (action==UserAction.Dictate)
        {
            await Controller.Dictate(fromKey);
            return;
        }
        if (action is UserAction.Snippet or UserAction.DirectSnippet or UserAction.AcceptSnippet)
        {
            await Controller.Snippet(action,slot);
            return;
        }
        if (action is UserAction.Edit or UserAction.Translate) await Controller.TransformSelection(action);
    }

    internal void Notify(string text) => tray?.ShowBalloonTip(2400, "AI 输入助手", text, Forms.ToolTipIcon.Info);

    internal void OpenDraft()
    {
        StopObserving();
        if (listening != null) return;
        if (draft != null) { draft.Present(); return; }
        notice?.Close();
        var editor = new DraftWindow(services, () => OpenSettings());
        editor.SpeakRequested += () => SpeakRequirement(false);
        editor.DictationRequested += () =>
        {
            if (listening != null) StopListening();
            else if (editor.Empty) SpeakDraft(VoiceUse.DraftBody,false);
        };
        editor.CancelVoice += CancelListening;
        editor.MemoryRequested += (name,seed) => OpenMemory(name,seed,editor);
        draft = editor;
        MainWindow = editor;
        editor.Closed += (_, _) => draft = null;
        editor.Present();
    }

    internal void AfterCommit(Feedback? feedback,Preferences prefs)
    {
        lastProof = feedback?.Session;
        settlement = feedback == null ? Task.CompletedTask : Settle(feedback,prefs);
        if (prefs.Learn && prefs.ObserveCorrections && feedback!=null &&
            Array.IndexOf(prefs.LearnKinds,MemoryKind.Term)>=0) _ = Observe(feedback.Context);
        ShowNotice(targets.ClipboardWarning ?? "已写入", 9,
            ("再改", async () => { notice?.Close(); await Last(false); }),
            ("撤回", async () => { notice?.Close(); await Last(true); }));
    }

    private void StopObserving()
    {
        ++watchVersion;
        observation?.Dispose();
        observation=null;
    }

    private async Task Observe(MemoryContext scope)
    {
        StopObserving();
        int started=watchVersion;
        var observer=await targets.WatchLastAsync((alias,key)=>
        {
            if (started!=watchVersion) return;
            ShowNotice($"刚才的修正   {alias} → {key}",8,
                ("记住",()=> { notice?.Close(); OpenMemory(scope.App,key,alias:alias); }),
                ("忽略",()=>notice?.Close()));
        });
        if (started==watchVersion) observation=observer;
        else observer?.Dispose();
    }

    private async Task Settle(Feedback feedback,Preferences prefs)
    {
        try { await services.Book.Learn(feedback,prefs,()=>services.Options); }
        catch (AssistantException e) { Notify("已写入，学习记录未保存。" + e.Message); }
    }

    internal async Task Last(bool undo)
    {
        StopObserving();
        if (acquiring || Controller.Busy) return;
        acquiring = true;
        try
        {
            if (undo)
            {
                var receipt = await Controller.Undo();
                if (receipt.Success && lastProof is Guid id)
                {
                    await settlement;
                    try { await services.Book.Undo(id); }
                    catch (AssistantException e) { Notify("正文已撤回，学习记录未撤销。" + e.Message); }
                }
                return;
            }
            await Controller.TransformSelection(UserAction.Edit,again:true,proof:lastProof);
        }
        finally { acquiring = false; }
    }

    internal void ShowNotice(string text,int seconds,params (string Label,Action Click)[] actions) =>
        PresentNotice(new Notice(text,Controller.Location,actions),seconds);

    internal Notice ShowProgress(string text,Action cancel,params (string Label,Action Click)[] actions) =>
        PresentNotice(new Notice(text,Controller.Location,[..actions,("取消",cancel)]) { CancelOnDismiss=cancel },0);

    private Notice PresentNotice(Notice shown,int seconds)
    {
        ClearNotice();
        Controller.CloseBar();
        notice=shown;
        // Destroying the HWND can synchronously report a focus change. Detach
        // first so that it can't close the same notice a second time.
        shown.Closing+=(_,_)=>notice=null;
        shown.Closed+=(_,_)=>Controller.Refresh();
        if (seconds>0) shown.Expire(seconds);
        shown.Show();
        return shown;
    }

    private void OnPreferenceChanged(object sender,UserPreferenceChangedEventArgs e) =>
        Dispatcher.InvokeAsync(() =>
        {
            if (services.Options.ToolbarTheme==BarTheme.System) appearance.Apply(services.Options);
            if (settings?.ThemeChoice.SelectedValue is BarTheme.System) settings.UpdatePreview();
        });

    internal Preferences Options => services.Options;

    internal async Task SetToolbar(bool? visible=null,BarTheme? theme=null,BarSize? size=null,bool? iconsOnly=null)
    {
        var before=services.Options;
        var next=before with { ShowToolbar=visible ?? before.ShowToolbar, ToolbarTheme=theme ?? before.ToolbarTheme,
            ToolbarSize=size ?? before.ToolbarSize, ToolbarIconsOnly=iconsOnly ?? before.ToolbarIconsOnly };
        if (next==before) return;
        try
        {
            await services.Settings.Save(before,next);
            if (settings!=null && visible!=null) settings.ShowInputBar.IsChecked=visible;
            if (settings!=null && theme!=null) settings.ThemeChoice.SelectedValue=theme;
            if (settings!=null && size!=null) settings.SizeChoice.SelectedValue=size;
            if (settings!=null && iconsOnly!=null) settings.IconsOnly.IsChecked=iconsOnly;
        }
        catch (AssistantException ex) { Notify(ex.Message); }
    }

    private void OnSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.InvokeAsync(() =>
            {
                Controller.Cancel();
                Controller.DiscardRecovery();
                StopObserving();
                CancelListening();
                settings?.Close();
                memory?.Close();
                draft?.Close();
                notice?.Close();
                _ = targets.ForgetAsync();
            });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        StopObserving();
        CancelListening();
        SystemEvents.SessionSwitch -= OnSwitch;
        SystemEvents.UserPreferenceChanged-=OnPreferenceChanged;
        secondLaunch?.Unregister(null);
        if (tray is not null) { tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Icon?.Dispose(); tray.Dispose(); }
        Controller?.Dispose();
        hotkeys?.Dispose();
        targets?.Dispose();
        services?.Dispose();
        if (smokeFolder != null && Directory.Exists(smokeFolder))
        {
            File.Delete(Path.Combine(smokeFolder, "workspace.db"));
            Directory.Delete(smokeFolder);
        }
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
