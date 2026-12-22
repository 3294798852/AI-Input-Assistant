using System;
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
    private Hotkeys hotkeys = null!;
    private Targets targets = null!;
    private DraftWindow? draft;
    private Notice? notice;
    private bool acquiring;
    private int session;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(false, @"Local\InputAssistant.x64", out var first);
        activate = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\InputAssistant.Open");
        if (!first) { activate.Set(); Shutdown(); return; }
        targets = new();
        hotkeys = new();
        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("新建草稿", null, (_, _) => OpenDraft());
        menu.Items.Add("退出", null, (_, _) => Shutdown());
        tray = new Forms.NotifyIcon
        {
            Text = "AI 输入助手 · Ctrl+Alt+D 听写 / E 编辑",
            Icon = System.Drawing.SystemIcons.Application, ContextMenuStrip = menu, Visible = true
        };
        tray.DoubleClick += (_, _) => OpenDraft();
        secondLaunch = ThreadPool.RegisterWaitForSingleObject(activate,
            (_, _) => Dispatcher.BeginInvoke(OpenDraft), null, Timeout.Infinite, false);
        SystemEvents.SessionSwitch += OnSwitch;
        hotkeys.Triggered += async action => await OnAction(action);
        if (!hotkeys.Register(UserAction.Edit, 'E')) Notify("编辑快捷键已被占用。");
        if (!hotkeys.Register(UserAction.Dictate, 'D')) Notify("听写快捷键已被占用。");
        if (Array.Exists(e.Args, x => x == "--smoke"))
        {
            OpenDraft();
            _ = Dispatcher.InvokeAsync(Shutdown, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
        else if (!Array.Exists(e.Args, x => x == "--tray")) OpenDraft();
    }

    private async Task OnAction(UserAction action)
    {
        if (acquiring || draft is { IsActive: true } or { Busy: true }) return;
        acquiring = true;
        try
        {
            int revision = session;
            notice?.Close();
            var target = await targets.CaptureAsync();
            if (revision != session) return;
            if (target.Access == Access.Forbidden) { Notify(target.Hint); return; }
            if (action == UserAction.Edit) ShowDraft(target);
            else Notify("请先设置语音转写服务。");
        }
        finally { acquiring = false; }
    }

    private void Notify(string text) => tray?.ShowBalloonTip(2400, "AI 输入助手", text, Forms.ToolTipIcon.Info);

    private void OpenDraft()
    {
        if (draft != null) { draft.Activate(); return; }
        ShowDraft(Target.NoTarget(""));
    }

    private void ShowDraft(Target target)
    {
        if (draft != null)
        {
            draft.BindTarget(target);
            draft.Activate();
            return;
        }
        notice?.Close();
        var editor = new DraftWindow(target, targets);
        draft = editor;
        MainWindow = editor;
        editor.Applied += AfterCommit;
        editor.Closed += (_, _) => draft = null;
        editor.Show();
        editor.Activate();
    }

    private void AfterCommit()
    {
        ShowNotice(targets.ClipboardWarning ?? "已写入", 9,
            ("改刚才", async () => { notice?.Close(); await Last(false); }),
            ("撤回", async () => { notice?.Close(); await Last(true); }));
    }

    private async Task Last(bool undo)
    {
        if (acquiring || draft != null) return;
        acquiring = true;
        var active = session;
        try
        {
            if (undo)
            {
                var receipt = await targets.UndoAsync();
                if (active == session) ShowNotice(receipt.Detail, 5);
                return;
            }
            var selected = await targets.SelectLastAsync();
            if (active != session) return;
            if (selected.Writable) ShowDraft(selected);
            else ShowNotice(selected.Hint, 5);
        }
        finally { acquiring = false; }
    }

    private void ShowNotice(string text, int seconds, params (string Label, Action Click)[] actions)
    {
        notice?.Close();
        notice = new Notice(text, actions);
        notice.Closed += (_, _) => notice = null;
        notice.Show();
        if (seconds > 0) notice.Expire(seconds);
    }

    private void OnSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionLogoff
            or SessionSwitchReason.ConsoleDisconnect or SessionSwitchReason.RemoteDisconnect)
            Dispatcher.InvokeAsync(() =>
            {
                ++session;
                draft?.Close();
                notice?.Close();
                _ = targets.ForgetAsync();
            });
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.SessionSwitch -= OnSwitch;
        secondLaunch?.Unregister(null);
        if (tray is not null) { tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); }
        hotkeys?.Dispose();
        targets?.Dispose();
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
