using System;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.Desktop;

internal partial class DraftWindow : Window
{
    private readonly Targets targets;
    private Target target;
    private CancellationTokenSource? writing;
    private bool closing;
    internal event Action? Applied;
    internal bool Busy => writing != null;

    internal DraftWindow(Target target, Targets targets)
    {
        this.targets = targets;
        this.target = target;
        InitializeComponent();
        BindTarget(target);
        Body.Text = target.Text;
        Loaded += (_, _) => { Body.Focus(); Body.CaretIndex = Body.Text.Length; };
    }

    internal void BindTarget(Target next)
    {
        target = next;
        bool selection = target.Access == Access.Selection;
        Heading.Text = selection ? "编辑选区" : "文字草稿";
        Destination.Text = target.Writable ? target.App + (selection ? "  ·  只替换选中文字" : "  ·  插入原光标") : "独立草稿";
        OriginalPanel.Visibility = selection ? Visibility.Visible : Visibility.Collapsed;
        OriginalPanel.IsExpanded = selection;
        Original.Text = next.Text;
        Write.Content = selection ? "替换选区" : "写入原处";
        Status.Text = next.Writable ? "Ctrl + Enter 确认写入，Esc 取消" :
            next.Hint + "  在目标输入框按编辑快捷键定位。";
        RefreshWrite();
    }

    private void BodyChanged(object sender, TextChangedEventArgs e)
    {
        Count.Text = new StringInfo(Body.Text).LengthInTextElements + " 字";
        RefreshWrite();
    }

    private void RefreshWrite() => Write.IsEnabled = !Busy && target.Writable && Body.Text.Length > 0;

    private void Copy(object sender, RoutedEventArgs e)
    {
        if (Body.Text.Length == 0) return;
        try { Clipboard.SetText(Body.Text); Status.Text = "已复制，可在目标位置粘贴。"; }
        catch (COMException) { Status.Text = "剪贴板正忙，请稍后再试。"; }
    }

    private async void Apply(object? sender, RoutedEventArgs e) => await Confirm();

    private async Task Confirm()
    {
        if (!Write.IsEnabled) return;
        using var operation = new CancellationTokenSource();
        writing = operation;
        Body.IsReadOnly = true;
        RefreshWrite();
        Status.Text = "正在核对原位置…";
        var text = Body.Text;
        var handle = new WindowInteropHelper(this).Handle;
        Receipt receipt;
        try
        {
            receipt = await targets.RestoreFocusAsync(target, handle)
                ? await targets.CommitAsync(target, text, operation.Token)
                : new(target.Id, WriteState.NotWritten, "原位置已变化，请在目标位置重新按编辑快捷键。");
        }
        finally
        {
            writing = null;
            Body.IsReadOnly = false;
        }
        if (closing) { Close(); return; }
        if (receipt.Success)
        {
            Close();
            Applied?.Invoke();
            return;
        }
        if (receipt.State == WriteState.Unknown)
            target = Target.NoTarget(receipt.Detail);
        Status.Text = receipt.Detail;
        RefreshWrite();
        if (IsVisible && !IsActive) System.Media.SystemSounds.Exclamation.Play();
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            if (writing != null) writing.Cancel();
            else Close();
        }
        else if (e.Key == Key.Return && Keyboard.Modifiers == ModifierKeys.Control)
        {
            e.Handled = true;
            if (!e.IsRepeat) Apply(sender, e);
        }
    }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (writing == null) return;
        e.Cancel = true;
        closing = true;
        writing.Cancel();
    }
}
