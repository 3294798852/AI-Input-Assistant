using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using InputAssistant.Core;
using InputAssistant.Windows;
using Forms = System.Windows.Forms;

namespace InputAssistant.Desktop;

public partial class App : Application
{
    private Mutex? instance;
    private EventWaitHandle? activate;
    private RegisteredWaitHandle? secondLaunch;
    private Forms.NotifyIcon? tray;
    private Hotkeys? hotkeys;
    private Targets? targets;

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
        hotkeys.Triggered += async action => await OnAction(action);
        if (!hotkeys.Register(UserAction.Edit, 'E')) Notify("编辑快捷键已被占用。");
        if (!hotkeys.Register(UserAction.Dictate, 'D')) Notify("听写快捷键已被占用。");
        if (Array.Exists(e.Args, x => x == "--smoke"))
        {
            _ = Dispatcher.InvokeAsync(Shutdown, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }
    }

    private async Task OnAction(UserAction action)
    {
        var target = await targets!.CaptureAsync();
        if (target.Access == Access.Forbidden) { Notify(target.Hint); return; }
        if (action == UserAction.Edit) ShowDraft(target);
        else Notify(target.Writable ? $"已定位 {target.App}" : target.Hint);
    }

    private void Notify(string text) => tray?.ShowBalloonTip(2400, "AI 输入助手", text, Forms.ToolTipIcon.Info);

    private void OpenDraft() => ShowDraft(Target.NoTarget("独立草稿"));

    private void ShowDraft(Target target)
    {
        if (MainWindow is { IsVisible: true } old) { old.Activate(); return; }
        var editor = new TextBox { Text = target.Text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontSize = 17, Margin = new Thickness(16), Padding = new Thickness(12) };
        MainWindow = new Window { Title = $"AI 输入助手   {target.App}  {target.Hint}", Width = 640,
            Height = 440, WindowStartupLocation = WindowStartupLocation.CenterScreen, Content = editor };
        MainWindow.Show();
        editor.Focus();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        secondLaunch?.Unregister(null);
        if (tray is not null) { tray.Visible = false; tray.ContextMenuStrip?.Dispose(); tray.Dispose(); }
        hotkeys?.Dispose();
        targets?.Dispose();
        activate?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
