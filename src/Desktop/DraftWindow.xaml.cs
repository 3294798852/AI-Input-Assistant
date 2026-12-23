using System;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.IO;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class DraftWindow : WorkspaceWindow
{
    private readonly Services services;
    private readonly Action openSettings;
    private readonly Draft draft;
    private CancellationTokenSource? generation;
    private bool showing;
    private bool dirty;
    private Review? review;
    private RequirementOrigin origin;
    private AudioTape? recording;
    private MemoryStream? playback;
    private SoundPlayer? player;
    private bool dictating;
    private bool oral;
    private bool recordingBody;
    internal bool Empty => !Busy && draft.Count==1 && draft.Original.Length==0 &&
        Body.Text.Length==0 && Instruction.Text.Length==0 && recording==null;
    public event Action? SpeakRequested;
    internal event Action? DictationRequested;
    public event Action? CancelVoice;
    internal bool Busy => generation != null || dictating;

    internal DraftWindow(Services services, Action openSettings)
    {
        this.services = services;
        this.openSettings = openSettings;
        draft = new();
        InitializeComponent();
        ShowVersion();
        SettingsChanged(services.Options, services.Options);
        services.Settings.Changed += SettingsChanged;
        InitReferences();
        Closed += (_, _) =>
        {
            services.Settings.Changed -= SettingsChanged;
            ReleaseRecording();
            CloseReferences();
        };
        Instruction.TextChanged += (_, _) =>
        {
            origin = RequirementOrigin.Keyboard;
            RefreshStart();
            RefreshActions();
        };
        Loaded += (_, _) => { Body.Focus(); Body.CaretIndex = Body.Text.Length; };
    }

    public Task CleanVoice() => Revise(EditKind.Clean,new("",RequirementOrigin.Shortcut));

    internal void LocalPreview()
    {
        var refs = ResolveReferences("");
        var candidate = LocalEdits.Preview(Body.Text,refs);
        if (candidate==null) return;
        var request = draft.Prepare(EditKind.Clean,new("",RequirementOrigin.Shortcut));
        var changes = Intent.Check(request,candidate with { Issues=[] });
        draft.Accept(draft.Revision,request,candidate,changes with {Warnings=[..candidate.Issues,..changes.Warnings]});
        usingPrivate=true;
        ShowVersion();
        Status.Text = "已根据本机记忆生成预览，可回到原话。";
    }

    public void Hearing(bool active, bool intoBody = false)
    {
        dictating = active;
        recordingBody = active && intoBody;
        if (intoBody)
        {
            Body.IsReadOnly = active;
            PasteButton.IsEnabled = !active;
            Dictate.Content = active ? "停止听写" : "开始听写";
            Ui.SetIcon(Dictate, (System.Windows.Media.Geometry)FindResource(active ? "IconStop" : "IconMicSolid"));
            if (active) Ui.SetHint(Body, "正在听写…");
            else
            {
                Body.ClearValue(Ui.HintProperty);
                Body.Focus();
            }
        }
        Speak.Content = active ? "停止" : "说要求";
        Instruction.IsReadOnly = active;
        Quick.IsEnabled = History.IsEnabled = Replay.IsEnabled = !active;
        RefreshStart();
        RefreshActions();
    }

    public void Received(string requirement, AudioTape tape)
    {
        oral=true;
        Instruction.Text = (Instruction.Text.TrimEnd() + " " + requirement).Trim();
        origin = RequirementOrigin.Voice;
        Attach(tape);
        Instruction.Focus();
        Instruction.CaretIndex = Instruction.Text.Length;
        Status.Text = "已填入语音要求，请核对后生成。";
    }

    private void ReleaseRecording()
    {
        player?.Stop();
        player?.Dispose();
        playback?.Dispose();
        recording?.Dispose();
        recording = null;
        playback = null;
        player = null;
    }

    public void Attach(AudioTape tape)
    {
        ReleaseRecording();
        recording = tape;
        Replay.Visibility = Visibility.Visible;
        Replay.ToolTip = $"回听本次录音，{tape.Duration.TotalSeconds:F1} 秒";
    }

    private void Play(object sender, RoutedEventArgs e)
    {
        if (recording == null) return;
        try
        {
            playback ??= recording.ForPlayback();
            player ??= new SoundPlayer(playback);
            player.Play();
        }
        catch (Exception) { Status.Text = "回听失败，请检查播放设备。"; }
    }

    private void SpeakInstruction(object sender, RoutedEventArgs e)
    {
        if (!Busy || dictating) { player?.Stop(); SpeakRequested?.Invoke(); }
    }

    private void ShowHistory(object sender, RoutedEventArgs e) =>
        Version.Text = $"第 {draft.Count} 稿  ·  {new StringInfo(Body.Text).LengthInTextElements} 字";

    private void ToggleOriginal(object sender, RoutedEventArgs e) =>
        Quote.Visibility = OriginalPanel.IsChecked ? Visibility.Visible : Visibility.Collapsed;

    private void HideOriginal(object sender, RoutedEventArgs e)
    {
        OriginalPanel.IsChecked = false;
        ToggleOriginal(sender,e);
    }

    private void Paste(object sender, RoutedEventArgs e)
    {
        Body.Focus();
        Body.Paste();
        if (Body.Text.Length == 0) Status.Text = "剪贴板里没有可粘贴的文字。";
    }

    private void StartDictation(object sender, RoutedEventArgs e)
    {
        if (Empty || dictating) DictationRequested?.Invoke();
    }

    internal void ReceiveBody(string text)
    {
        oral = true;
        draft.Manual(text);
        Status.Text = "";
        ShowVersion();
        Body.Focus();
        Body.CaretIndex = Body.Text.Length;
    }

    private void RefreshStart()
    {
        bool start = Empty || recordingBody;
        InputActions.Visibility = start ? Visibility.Visible : Visibility.Collapsed;
        Requirements.Visibility = History.Visibility = start ? Visibility.Collapsed : Visibility.Visible;
    }

    private void BodyChanged(object sender, TextChangedEventArgs e)
    {
        RefreshStart();
        if (!showing)
        {
            dirty = true;
            review = null;
            Alert.Visibility = Visibility.Collapsed;
            CompareButton.Visibility = Visibility.Collapsed;
            Status.Text = "";
        }
        RefreshActions();
    }

    private void SettingsChanged(Preferences before, Preferences next)
    {
        if (!ReferenceEquals(before, next)) generation?.Cancel();
        if (before.Project != next.Project || before.ShareMemory != next.ShareMemory || before.AppProjects != next.AppProjects)
            RefreshMemory();
        var active = next.Models.FirstOrDefault(x => x.Id == next.Editor);
        Dictate.ToolTip = $"目标应用中按 Ctrl + Alt + {next.SpeakKey} 听写";
        Speak.ToolTip = $"口述修改要求  ·  Ctrl + Alt + {next.SpeakKey}";
        SettingsButton.ToolTip = active == null ? "模型与输入设置" : $"文字模型  ·  {active.Name}  ·  {active.Model}";
        if (before.Editor != next.Editor && !Empty) Status.Text = "已切换改稿服务，请核对接收方。";
    }

    private void OpenSettings(object sender, RoutedEventArgs e) => openSettings();

    private void ShowVersion()
    {
        showing = true;
        Body.Text = draft.Current.Text;
        Original.Text=draft.Original;
        OriginalPanel.Visibility=draft.Count>1 ? Visibility.Visible : Visibility.Collapsed;
        if (draft.Count==1) { OriginalPanel.IsChecked=false; Quote.Visibility=Visibility.Collapsed; }
        dirty = false;
        showing = false;
        review = draft.Current.Review;
        BackItem.Visibility = ResetItem.Visibility = draft.Count > 1 ? Visibility.Visible : Visibility.Collapsed;
        CompareButton.Visibility = review != null ? Visibility.Visible : Visibility.Collapsed;
        CompareButton.Content = review is { Changes.Count: > 0 } ? $"对照 {review.Changes.Count} 处修改" : "对照修改";
        Prior.Text = string.Join("  ·  ", draft.Current.Instructions.Select(x => x.Text));
        Prior.Visibility = Prior.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        var warnings = review?.Warnings;
        Alert.Visibility = warnings is { Length: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        if (warnings is { Length: > 0 })
        {
            AlertText.Text = warnings.Length > 1 ? $"{warnings[0]}  等 {warnings.Length} 项" : warnings[0];
            Alert.ToolTip = string.Join("\n", warnings);
        }
        RefreshStart();
        RefreshActions();
    }

    private void Back(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        if (!dirty) draft.Back();
        ShowVersion();
        Status.Text = "已恢复上一稿及其要求。";
    }

    private void Reset(object sender, RoutedEventArgs e)
    {
        if (Busy) return;
        draft.Reset();
        Instruction.Clear();
        ShowVersion();
        Status.Text = "已回到原稿，历史要求已清空。";
    }

    private void Compare(object sender, RoutedEventArgs e)
    {
        if (review == null || Busy) return;
        var dialog = new ReviewWindow(draft.PreviousText, draft.Current.Text, review) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Result==Body.Text) return;
        var last = draft.Prepare(EditKind.Edit,new("还原勾选项",RequirementOrigin.Shortcut));
        var updated = Intent.Check(last,new(dialog.Result,[],[]),draft.Original);
        draft.Manual(dialog.Result,updated);
        ShowVersion();
        Status.Text = "已还原所选修改。";
    }

    private async void QuickEdit(object sender, RoutedEventArgs e)
    {
        var instruction = (string)((MenuItem)sender).Tag;
        bool clean = instruction == "整理";
        await Revise(clean ? EditKind.Clean : EditKind.Edit,
            new(clean ? "" : instruction, RequirementOrigin.Shortcut));
    }

    private async void GenerateEdit(object sender, RoutedEventArgs e)
    {
        if (generation != null) { generation.Cancel(); return; }
        await Revise(EditKind.Edit, new(Instruction.Text.Trim(), origin));
    }

    private async Task Revise(EditKind kind, Requirement input)
    {
        if (Busy) return;
        using var cts = new CancellationTokenSource();
        try
        {
            var plan = services.Options.Resolve(Lane.Text);
            if (plan == null) { Status.Text = "请在模型设置中启用文字编辑。"; openSettings(); return; }
            draft.Manual(Body.Text);
            var work=services.Prepare(draft,kind,input,plan,services.Options.Context(""),ignore);
            var request=work.Request;
            var refs=work.References;
            if (!ConfirmReceiver(plan,request)) return;
            int revision = draft.Revision;
            generation = cts;
            Body.IsReadOnly = Instruction.IsReadOnly = true;
            Quick.IsEnabled = History.IsEnabled = false;
            Generate.Content = "取消生成";
            RefreshActions();
            Status.Text = $"正在使用 {plan.Receiver} 改稿…";
            var (answer,result)=await services.Generate(work,cts.Token);
            if (!draft.Accept(revision, request, answer, result)) return;
            var attached = answer.Attached.ToHashSet();
            sent = refs.Hits.Where(h=>h.CanShare(plan,services.Options) && attached.Contains(h.AsHint()))
                .Select(h=>h.Item.Id).ToHashSet();
            if (input.Origin != RequirementOrigin.Shortcut) Instruction.Clear();
            origin = RequirementOrigin.Keyboard;
            ShowVersion();
            Status.Text = result.Changes.Count == 0 ? "模型保留了原文。" : "";
        }
        catch (OperationCanceledException) { Status.Text = "已取消生成，保留工作稿。"; }
        catch (AssistantException ex) { Status.Text = ex.Message; }
        finally
        {
            generation = null;
            Body.IsReadOnly = Instruction.IsReadOnly = false;
            Quick.IsEnabled = History.IsEnabled = true;
            Generate.Content = "生成改稿";
            RefreshActions();
        }
    }

    private void RefreshActions()
    {
        CopyButton.IsEnabled = Body.Text.Length > 0;
        Generate.IsEnabled = generation != null || (!Busy && !string.IsNullOrWhiteSpace(Instruction.Text));
    }

    private void Copy(object sender, RoutedEventArgs e)
    {
        if (Body.Text.Length == 0) return;
        try { Clipboard.SetText(Body.Text); Status.Text = "已复制，可在目标位置粘贴。"; }
        catch (COMException) { Status.Text = "剪贴板正忙，请稍后再试。"; }
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.R && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat && !Busy) GenerateEdit(sender,e);
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (dictating) CancelVoice?.Invoke();
            else if (generation != null) generation.Cancel();
            else Close();
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (dictating) CancelVoice?.Invoke();
        generation?.Cancel();
    }
}
