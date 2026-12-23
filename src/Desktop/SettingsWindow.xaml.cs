using System;
using System.Linq;
using System.Windows;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal partial class SettingsWindow : WorkspaceWindow
{
    private readonly Services services;
    private readonly Appearance preview = new();
    internal SettingsWindow(Services services, Lane lane = Lane.Text)
    {
        this.services = services;
        InitializeComponent();
        var prefs = services.Options;
        EditKey.ItemsSource = SpeakKey.ItemsSource = TranslateKey.ItemsSource = SnippetKey.ItemsSource = "ABCDEFGHIJKLMNOPQRSTUVWXYZ".ToCharArray();
        EditKey.SelectedItem = prefs.EditKey;
        TranslateKey.SelectedItem = prefs.TranslateKey;
        SpeakKey.SelectedItem = prefs.SpeakKey;
        SnippetKey.SelectedItem=prefs.SnippetKey;
        CandidateKey.ItemsSource=Enumerable.Range(0,10).ToArray();
        CandidateKey.SelectedItem=prefs.FirstCandidateKey;
        ShowInputBar.IsChecked=prefs.ShowToolbar;
        IconsOnly.IsChecked=prefs.ToolbarIconsOnly;
        SizeChoice.ItemsSource=Appearance.Sizes;
        SizeChoice.SelectedValue=prefs.ToolbarSize;
        ThemeChoice.ItemsSource=Appearance.Choices;
        ThemeChoice.SelectedValue=prefs.ToolbarTheme;
        SizeChoice.SelectionChanged += SelectSegment;
        ThemeChoice.SelectionChanged += SelectSegment;
        IconsOnly.Checked += (_,_) => UpdatePreview();
        IconsOnly.Unchecked += (_,_) => UpdatePreview();
        UpdatePreview();
        Suggestions.IsChecked=prefs.SuggestSnippets;
        TemporaryPaste.IsChecked=prefs.AllowTemporaryPaste;
        ToolbarApps.Text=string.Join(", ",prefs.HiddenToolbarApps);
        SuggestionApps.Text=string.Join(", ",prefs.NoSuggestionApps);
        Offline.IsChecked = prefs.Offline;
        Share.IsChecked = prefs.ShareMemory;
        Learn.IsChecked = prefs.Learn;
        TermLearning.IsChecked = prefs.LearnKinds.Contains(MemoryKind.Term);
        StyleLearning.IsChecked = prefs.LearnKinds.Contains(MemoryKind.Style);
        FactLearning.IsChecked = prefs.LearnKinds.Contains(MemoryKind.Fact);
        Observe.IsChecked = prefs.ObserveCorrections;
        Device.ItemsSource = new[] { new InputDevice(prefs.Device,prefs.Device == "" ? "系统默认麦克风" : "已选择的麦克风") };
        Device.SelectedIndex = 0;
        Hold.IsChecked = prefs.HoldToSpeak;
        Clean.IsChecked = prefs.CleanSpeech;
        Preview.IsChecked = prefs.Preview;
        EditorPane.Init(services, Lane.Text, SetStatus);
        SpeechPane.Init(services, Lane.Speech, SetStatus);
        TranslationPane.Init(services, Lane.Translation, SetStatus);
        SelectLane(lane);
        SetStatus("");
        Tabs.SelectionChanged += (_,e) =>
        {
            if (e.OriginalSource == Tabs) Status.Text = InputTab.IsSelected ? KeyWarning : "";
        };
        Closed += (_,_) => { EditorPane.CancelTest(); SpeechPane.CancelTest(); TranslationPane.CancelTest(); };
    }
    internal void SelectLane(Lane lane) => Tabs.SelectedIndex=(int)lane;

    private void SelectSegment(object sender,System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // Ctrl+click on a selected ListBox item can deselect the only segment.
        var choices = (System.Windows.Controls.ListBox)sender;
        if (choices.SelectedIndex<0) choices.SelectedItem=e.RemovedItems[0];
        else UpdatePreview();
    }

    internal void UpdatePreview()
    {
        if (SizeChoice.SelectedValue is BarSize size && ThemeChoice.SelectedValue is BarTheme theme)
            preview.Apply(BarPreview.Resources,size,IconsOnly.IsChecked==true,theme);
    }
    private static string KeyWarning => (Application.Current as App)?.KeyWarning ?? "";
    private static string[] Apps(string names) => names.Split([',','，','、',';','\n'],
        StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(x=>x.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ? x[..^4] : x)
        .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();

    private async void GetDevices(object sender, EventArgs e)
    {
        string selected = Device.SelectedValue as string ?? "";
        try
        {
            var list = await System.Threading.Tasks.Task.Run(Microphone.Devices);
            if (list.All(d => d.Id != selected)) list.Add(new(selected,"先前设备已断开"));
            Device.ItemsSource = list;
            Device.SelectedValue = selected;
        }
        catch (Exception) { SetStatus("无法枚举录音设备，请检查 Windows 的音频设置。"); }
    }
    private void SetStatus(string message)
    {
        Status.Text = message;
        var prefs = services.Options;
        Summary.Text = prefs.Offline ? "仅本机" : "";
        Summary.Visibility = prefs.Offline ? Visibility.Visible : Visibility.Collapsed;
        ShowActive(CurrentEditor, "文字", prefs.Editor);
        ShowActive(CurrentSpeech, "语音", prefs.Recognizer);
        TranslationPane.ActiveEditor.Text = prefs.Models.FirstOrDefault(m => m.Id == prefs.Editor)?.Name ?? "尚未启用文字模型";

        void ShowActive(System.Windows.Controls.TextBlock label, string kind, Guid? id)
        {
            label.Visibility = id == null ? Visibility.Collapsed : Visibility.Visible;
            label.Text = kind + "  ·  " + prefs.Models.FirstOrDefault(m => m.Id == id)?.Name;
        }
    }
    private async void SaveOptions(object sender, RoutedEventArgs e)
    {
        var before = services.Options;
        var kinds = new System.Collections.Generic.List<MemoryKind>();
        if (TermLearning.IsChecked==true) kinds.Add(MemoryKind.Term);
        if (StyleLearning.IsChecked==true) kinds.Add(MemoryKind.Style);
        if (FactLearning.IsChecked==true) kinds.Add(MemoryKind.Fact);
        var next = before with { Offline = Offline.IsChecked == true, InlineIntroduced=true,
            Learn = Learn.IsChecked==true, LearnKinds=kinds.ToArray(), ObserveCorrections=Observe.IsChecked==true,
            ShareMemory = Share.IsChecked == true,
            Device = Device.SelectedValue as string ?? before.Device, HoldToSpeak = Hold.IsChecked == true,
            CleanSpeech = Clean.IsChecked == true, Preview = Preview.IsChecked == true,
            SnippetKey=SnippetKey.SelectedItem as char?, TranslateKey=TranslateKey.SelectedItem as char?,
            FirstCandidateKey=(int)CandidateKey.SelectedItem,
            ShowToolbar=ShowInputBar.IsChecked==true, SuggestSnippets=Suggestions.IsChecked==true,
            ToolbarTheme=ThemeChoice.SelectedValue is BarTheme theme ? theme : BarTheme.System,
            ToolbarSize=(BarSize)SizeChoice.SelectedValue, ToolbarIconsOnly=IconsOnly.IsChecked==true,
            AllowTemporaryPaste=TemporaryPaste.IsChecked==true,
            HiddenToolbarApps=Apps(ToolbarApps.Text), NoSuggestionApps=Apps(SuggestionApps.Text),
            EditKey = (char)EditKey.SelectedItem, SpeakKey = (char)SpeakKey.SelectedItem };
        if (Application.Current is App app)
        {
            foreach (var (key,old) in new (char?,char?)[]
                { (next.EditKey,before.EditKey),(next.SpeakKey,before.SpeakKey),
                  (next.TranslateKey,before.TranslateKey),(next.SnippetKey,before.SnippetKey) })
            {
                if (key==null || key==old || app.ShortcutAvailable(key.Value)) continue;
                SetStatus($"Ctrl+Alt+{key} 已被占用，请选择其他快捷键。");
                return;
            }
        }
        try
        {
            await services.Settings.Save(before, next);
            SetStatus("已保存。"+KeyWarning);
        }
        catch (AssistantException ex) { SetStatus(ex.Message); }
    }
}
