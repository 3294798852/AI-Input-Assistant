using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Automation.Text;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace InputAssistant.Windows;

public sealed partial class Targets
{
    private sealed record Applied(Snapshot After, string BeforeText, string Written, int Start, TextPatternRange? WrittenRange,
        string LeftBoundary);
    private Applied? last;
    private ClipboardLease? clipboard;
    public bool AllowTemporaryPaste { get; set; }

    public Task ForgetAsync() => Run(() => { current = null; last = null; return true; });

    public Task<bool> RestoreFocusAsync(Target target, nint panel) => Run(() =>
    {
        if (current is not { } mark || target.Id != mark.Target.Id || !mark.SameDocument) return false;
        if (Foreground != mark.Top)
        {
            if (Foreground != panel || !PInvoke.SetForegroundWindow((HWND)mark.Top)) return false;
            var watch = Stopwatch.StartNew();
            while (!SameFocus(mark) && watch.ElapsedMilliseconds < 450)
            {
                var active = Foreground;
                if (active != 0 && active != panel && active != mark.Top) return false;
                Thread.Sleep(12);
            }
        }
        return Matches(target);
    });

    public Task<Receipt> CommitAsync(Target target, string text, CancellationToken cancellation = default)
        => Run(() => Commit(target, text, false, cancellation));

    private static bool ModifiersReleased(CancellationToken token=default)
    {
        var watch=Stopwatch.StartNew();
        while (Hotkeys.IsDown(0x11) || Hotkeys.IsDown(0x12) || Hotkeys.IsDown(0x10)
            || Hotkeys.IsDown(0x5B) || Hotkeys.IsDown(0x5C))
        {
            if (watch.ElapsedMilliseconds>=1200 || token.IsCancellationRequested) return false;
            Thread.Sleep(12);
        }
        return true;
    }

    private static bool NeedsPaste(string text) =>
        text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029');

    private string? ContentIssue(Snapshot original,string text)
    {
        if (text.IndexOfAny(['\r','\n','\u2028','\u2029'])>=0 && SingleLine(original))
            return "当前输入框仅接受单行，未写入多行内容。";
        if (!original.DirectWrite && !AllowTemporaryPaste && NeedsPaste(text))
            return "此处写入换行或控制字符需要在「隐私与学习」允许临时粘贴。";
        return null;
    }

    private Receipt Commit(Target target, string text, bool undo, CancellationToken cancellation)
    {
        Receipt Fail(string detail) => new(target.Id, WriteState.NotWritten, detail);
        if (text.Contains('\0') || (!undo && text.Length == 0)) return Fail("内容为空或含有空字符。");
        if (!Matches(target) || current == null) return Fail("输入位置或原文已变化，请重新选择。");
        var original = current;
        bool prepared = false, issued = false;
        ClipboardWarning = null;
        Receipt result;
        try
        {
            if (ContentIssue(original,text) is string issue) return Fail(issue);
            if (!original.DirectWrite)
            {
                if (!ModifiersReleased(cancellation)) return Fail("请松开修饰键再提交。");
                if (text.Length > 0 && AllowTemporaryPaste)
                {
                    clipboard ??= new ClipboardLease();
                    prepared = clipboard.Begin(text);
                    if (!prepared && NeedsPaste(text))
                        return Fail("这段文字含换行或控制字符，当前剪贴板无法完整还原，未写入。");
                }
                if (!Matches(target) || (prepared && !clipboard!.StillOwned())) return Fail("焦点或剪贴板已改变。");
            }
            if (cancellation.IsCancellationRequested || !SameFocus(original)) return Fail("已取消或输入位置变化。");
            current = null; // Serialized take. Once issued, a timeout cannot cause a second write.
            last = null;
            issued = true;
            if (original.DirectWrite) ReplaceNative(original.Focus, text);
            else if (!Inject(prepared, text))
                throw new InvalidOperationException("键盘事件未完整发出。");
            result = ReadBack(original, text, undo);
        }
        catch (Exception e) when (IsHostError(e))
        {
            result = new(target.Id, issued ? WriteState.Unknown : WriteState.NotWritten,
                issued ? "无法核对写入结果，请在原应用检查。未重复写入。" : "目标已不可用。");
        }
        finally
        {
            if (prepared && !clipboard!.End())
                ClipboardWarning = "剪贴板被占用，请检查原内容是否已还原。";
        }
        return result;
    }

    public string? ClipboardWarning { get; private set; }

    private static unsafe void ReplaceNative(nint edit, string text)
    {
        fixed (char* ptr = text)
            Message(edit, 0xC2, 1, (nint)ptr);
    }

    private Receipt ReadBack(Snapshot before, string text, bool undo)
    {
        var watch = Stopwatch.StartNew();
        string expected = Normalize(text);
        do
        {
            if (!SameFocus(before)) { LastMismatch="readback-focus"; break; }
            var after = Inspect();
            if (after.Target.Access==Access.Unavailable && !before.Native)
            {
                LastMismatch="readback-unavailable";
                Thread.Sleep(24);
                continue;
            }
            if (after.Identity != before.Identity || after.Target.Access == Access.Forbidden)
            { LastMismatch="readback-identity"; break; }
            LastMismatch=after.Right!=before.Right ? "readback-right" : "readback-"+after.Target.Access;
            if (after.Target.Access == Access.Caret && after.Right == before.Right)
            {
                TextPatternRange? written = null;
                bool exact;
                if (before.Native)
                {
                    exact = after.Start == before.Start + text.Length &&
                        NativeSpan(after.Focus, before.Start, text.Length) == text &&
                        (before.Left + text).EndsWith(after.Left, StringComparison.Ordinal);
                }
                else
                {
                    written = RangeBehind(after, expected,out _);
                    exact = written != null && Normalize(Side(written, after.Document!, true)) == Normalize(before.Left);
                    LastMismatch=written==null ? "readback-range" : "readback-left";
                }
                if (exact)
                {
                    LastMismatch=null;
                    if (!undo) last = new(after with { Caption=before.Caption }, before.Target.Text, text, before.Start, written, before.Left);
                    return new(before.Target.Id, WriteState.Applied, undo ? "已撤回" : "已写入");
                }
            }
            if (before.Native) break;
            Thread.Sleep(24);
        } while (watch.ElapsedMilliseconds < 1100);
        return new(before.Target.Id, WriteState.Unknown, "未能确认完整写入，请检查原位置。未重复写入。");
    }

    private static string Normalize(string s) => s.ReplaceLineEndings("\n");

    private static TextPatternRange? RangeBehind(Snapshot after, string expected,out int chars)
    {
        var segment = after.Range!.Clone();
        chars = new StringInfo(expected).LengthInTextElements;
        if (chars == 0) return segment;
        Extend(segment,after.Document!,-chars);
        if (Normalize(segment.GetText(-1)) == expected) return segment;
        if (chars != expected.Length)
        {
            segment = after.Range.Clone();
            Extend(segment,after.Document!,-expected.Length);
            if (Normalize(segment.GetText(-1)) == expected) return segment;
        }
        return null;
    }

    private static unsafe string NativeSpan(nint hwnd, int start, int length)
    {
        var buffer = new char[checked(start + length + 1)];
        fixed (char* ptr = buffer)
        {
            int count = (int)Message(hwnd, 0xD, (nuint)buffer.Length, (nint)ptr);
            if (count < start + length) throw new InvalidOperationException();
            return new string(buffer, start, length);
        }
    }

    // Alt+digit can arrive before Alt is released. Re-read the actual caret after that wait.
    private Snapshot? SelectionCaret(Snapshot anchor,CancellationToken cancellation)
    {
        if (!anchor.Native && !ModifiersReleased(cancellation)) { LastMismatch="caret-modifier"; return null; }
        if (cancellation.IsCancellationRequested || !SameFocus(anchor)) { LastMismatch="caret-focus"; return null; }
        var now=Inspect(forSelection:true) with { Caption=anchor.Caption };
        LastMismatch=now.Target.Access!=Access.Caret ? "caret-"+now.Target.Access :
            now.Identity!=anchor.Identity ? "caret-control" : now.Start!=anchor.Start ? "caret-position" : null;
        return LastMismatch==null ? now : null;
    }

    public Task<Target> SelectLastAsync(CancellationToken cancellation=default) => Run(() => SelectLast(cancellation));

    private Target SelectLast(CancellationToken cancellation)
    {
        var missing = Target.NoTarget("刚才的内容或位置已改变，请重新选择。");
        if (last is not { } entry) return missing;
        try
        {
            var now=SelectionCaret(entry.After,cancellation);
            if (now==null) return missing;
            if (now.Left!=entry.After.Left) { LastMismatch="last-left"; return missing; }
            if (now.Right!=entry.After.Right) { LastMismatch="last-right"; return missing; }
            return SelectRange(now,entry.Start,entry.Written,entry.WrittenRange,missing,cancellation);
        }
        catch (Exception e) when (IsHostError(e)) { LastMismatch="last-"+e.GetType().Name; return missing; }
    }

    private Target SelectRange(Snapshot now,int start,string text,TextPatternRange? originalRange,Target missing,
        CancellationToken cancellation)
    {
        if (cancellation.IsCancellationRequested || !SameFocus(now)) return missing;
        bool keyboard=(now.Mirrored || now.Chromium) && !NeedsPaste(text);
        if (now.Mirrored && !keyboard) return missing;
        string expected=Normalize(text);
        if (now.Native)
        {
            if (NativeSpan(now.Focus, start, text.Length) != text) return missing;
            Message(now.Focus, 0xB1, (nuint)start, start + text.Length);
        }
        else
        {
            var range = RangeBehind(now,expected,out int count);
            if (range == null || originalRange!=null && !SameTextRange(range,originalRange))
            {
                LastMismatch=range==null ? "before-select-text" : "before-select-range";
                return originalRange==null ? missing : Target.NoTarget("无法确认刚才的文字范围，请重新选择。");
            }
            originalRange=range;
            if (cancellation.IsCancellationRequested || !SameFocus(now)) return missing;
            if (keyboard)
            {
                // A Chromium editor can accept Range.Select() without exposing the requested
                // selection. Move the real caret once, never combine the two mechanisms.
                var keys = new Input[count*2+2];
                keys[0] = new Input {Type=1,Key=0x10};
                for (int i=0;i<count;i++)
                {
                    keys[1+i*2] = new Input {Type=1,Key=0x25,Flags=1};
                    keys[2+i*2] = new Input {Type=1,Key=0x25,Flags=3};
                }
                keys[^1] = new Input {Type=1,Key=0x10,Flags=2};
                if (SendInput((uint)keys.Length,keys,Marshal.SizeOf<Input>())!=keys.Length) return missing;
            }
            else range.Select();
        }
        var watch = Stopwatch.StartNew();
        var selected = Inspect();
        // The provider can publish intermediate selections while extending the range.
        while (!now.Native && selected.Identity == now.Identity &&
               (selected.Target.Access == Access.Caret || keyboard && selected.Target.Text.Length<text.Length) &&
               watch.ElapsedMilliseconds < 400)
        {
            if (cancellation.IsCancellationRequested) return missing;
            Thread.Sleep(16);
            selected = Inspect();
        }
        if (cancellation.IsCancellationRequested || !SameFocus(now)) return missing;
        LastMismatch = selected.Identity != now.Identity ? "select-control" :
            selected.Target.Access != Access.Selection ? "select-"+selected.Target.Access :
            Normalize(selected.Target.Text) != expected ? "select-text" :
            (now.Native ? selected.Start != start : !SameTextRange(selected.Range!,originalRange!)) ? "select-range" : null;
        if (LastMismatch!=null)
            return Target.NoTarget("原应用没有选中刚才的文字，请重新选择。");
        current = selected with { Caption=now.Caption };
        last = null;
        return selected.Target;
    }

    public Task<Receipt> UndoAsync(CancellationToken cancellation = default) => Run(() =>
    {
        if (last is not { } latest || cancellation.IsCancellationRequested)
            return new Receipt(Guid.Empty, WriteState.NotWritten, "没有可撤回的内容。");
        var selected = SelectLast(cancellation);
        if (!selected.Writable) return new Receipt(Guid.Empty, WriteState.NotWritten, selected.Hint);
        return Commit(selected, latest.BeforeText, true, cancellation);
    });

    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct Input
    {
        [FieldOffset(0)] internal uint Type;
        [FieldOffset(8)] internal ushort Key;
        [FieldOffset(10)] internal ushort Scan;
        [FieldOffset(12)] internal uint Flags;
    }

    private static Input Key(ushort vk, bool up = false) => new() { Type = 1, Key = vk, Flags = up ? 2u : 0 };

    // An unassigned virtual key breaks a lone Alt without typing or releasing the user's modifiers.
    internal static void SuppressAltMenu() =>
        SendInput(2,[Key(0xE8),Key(0xE8,true)],Marshal.SizeOf<Input>());

    private static bool Inject(bool paste, string text)
    {
        Input[] events;
        if (text.Length == 0) events = [Key(0x2E), Key(0x2E,true)];
        else if (paste) events = [Key(0x11), Key(0x56), Key(0x56,true), Key(0x11,true)];
        else
        {
            // One ordered Unicode batch for a verified editable range. Never synthesize Enter or Tab.
            events = new Input[checked(2 * text.Length)];
            for (int i = 0; i < text.Length; ++i)
            {
                events[i * 2] = new Input { Type = 1, Scan = text[i], Flags = 4 };
                events[i * 2 + 1] = new Input { Type = 1, Scan = text[i], Flags = 6 };
            }
        }
        return SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);
}
