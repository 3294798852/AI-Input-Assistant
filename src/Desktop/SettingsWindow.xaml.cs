using System;
using System.Linq;
using System.Windows;
using InputAssistant.Core;

namespace InputAssistant.Desktop;

internal partial class SettingsWindow : Window
{
    private readonly Services services;
    internal SettingsWindow(Services services, Lane lane = Lane.Text)
    {
        this.services = services;
        InitializeComponent();
        MaxHeight = SystemParameters.WorkArea.Height;
        var prefs = services.Options;
        EditKey.ItemsSource = SpeakKey.ItemsSource = "ABCDEFGHIJKLMNOPQRSTUVWXYZ".ToCharArray();
        EditKey.SelectedItem = prefs.EditKey;
        SpeakKey.SelectedItem = prefs.SpeakKey;
        Offline.IsChecked = prefs.Offline;
        EditorPane.Init(services, Lane.Text, SetStatus);
        SpeechPane.Init(services, Lane.Speech, SetStatus);
        Tabs.SelectedIndex = lane == Lane.Text ? 0 : 1;
        SetStatus("选择已存方案，或新建连接后保存并启用。");
        Closed += (_,_) => { EditorPane.CancelTest(); SpeechPane.CancelTest(); };
    }
    private void SetStatus(string message)
    {
        Status.Text = message;
        var prefs = services.Options;
        string Name(Guid? id) => prefs.Models.FirstOrDefault(m => m.Id == id)?.Name ?? "关闭";
        Summary.Text = (prefs.Offline ? "仅本机    " : "") + $"文字  {Name(prefs.Editor)}     语音  {Name(prefs.Recognizer)}";
    }
    private async void SaveOptions(object sender, RoutedEventArgs e)
    {
        var before = services.Options;
        var next = before with { Offline = Offline.IsChecked == true,
            EditKey = (char)EditKey.SelectedItem, SpeakKey = (char)SpeakKey.SelectedItem };
        try
        {
            await services.Settings.Save(before, next);
            SetStatus("已保存。");
        }
        catch (AssistantException ex) { SetStatus(ex.Message); }
    }
    private void CloseWindow(object sender, RoutedEventArgs e) => Close();
}
