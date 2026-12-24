using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;

namespace InputAssistant.Windows;

// All AutomationElement/TextPatternRange objects stay on the same MTA thread.
public sealed partial class Targets : ITargetAccess, ICommitter, IDisposable
{
    private readonly BlockingCollection<Action> queue = new();
    private readonly Thread worker;
    private Snapshot? current;
    private const int Context = 24;

    private sealed record Snapshot(Target Target, nint Top, nint Focus, string Identity,
        int Start, string Left, string Right, TextPatternRange? Range = null)
    {
        internal bool Native => Range is null;
        internal TextPatternRange? Document { get; init; }
        internal bool RichEdit { get; init; }
        internal bool DirectWrite => Native || RichEdit;
        internal bool Mirrored { get; init; }
        internal bool Chromium { get; init; }
        internal int? Caption { get; init; }
        internal bool SameDocument => Caption==null || Caption==FieldEvents.Caption(Top);
    }

    public Targets()
    {
        worker = new Thread(() =>
        {
            foreach (var job in queue.GetConsumingEnumerable()) job();
            WatchField(null);
            clipboard?.Dispose();
        }) { IsBackground = true, Name = "InputAssistant.UIA" };
        worker.SetApartmentState(ApartmentState.MTA);
        worker.Start();
    }

    private Task<T> Run<T>(Func<T> f)
    {
        var result = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        queue.Add(() =>
        {
            try { result.SetResult(f()); }
            catch (Exception e) { result.SetException(e); }
        });
        return result.Task;
    }

    public Task<Target> CaptureAsync()
    {
        var origin=Focused();
        int caption=FieldEvents.Caption(origin.top);
        return Run(() =>
        {
            current = null;
            try
            {
                var value = Inspect() with { Caption=caption };
                if (origin.top!=value.Top || origin.field!=value.Focus || !SameFocus(value))
                    return Target.NoTarget("输入位置已变化，请重新选择。");
                current = value.Target.Writable ? value : null;
                return value.Target;
            }
            catch (Exception ex) when (IsHostError(ex))
            {
                return Target.NoTarget("无法读取当前选区，请在原应用重新定位。");
            }
        });
    }

    internal static bool IsHostError(Exception e) =>
        e is InvalidOperationException or COMException or ElementNotAvailableException or
            UnauthorizedAccessException or ArgumentException or TimeoutException or System.ComponentModel.Win32Exception
            or NotSupportedException;

    public Task<bool> IsCurrentAsync(Target target) => Run(() => Matches(target));
    internal string? LastMismatch { get; private set; }

    private bool Matches(Target target)
    {
        LastMismatch=null;
        bool Mismatch(string reason) { LastMismatch=reason; return false; }
        if (current is not { } original || original.Target.Id != target.Id) return Mismatch("expired");
        if (!SameFocus(original)) return Mismatch("foreground");
        try
        {
            var now = Inspect();
            if (!now.Target.Writable) return Mismatch(now.Target.Access + " " + now.Target.Hint);
            if (now.Identity != original.Identity || now.Top != original.Top || now.Focus != original.Focus) return Mismatch("control");
            if (now.Start != original.Start || now.Target.Text != original.Target.Text) return Mismatch("selection");
            if (now.Left != original.Left || now.Right != original.Right) return Mismatch("boundary");
            return original.Native || (now.Range != null && SameTextRange(original.Range!,now.Range)) || Mismatch("range");
        }
        catch (Exception e) when (IsHostError(e)) { return Mismatch(e.GetType().Name); }
    }

    public static (nint top, nint field, uint pid) Focused()
    {
        var top = PInvoke.GetForegroundWindow();
        var tid = PInvoke.GetWindowThreadProcessId(top, out uint pid);
        var info = new GUITHREADINFO { cbSize = (uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (tid == 0 || !PInvoke.GetGUIThreadInfo(tid, ref info)) return default;
        return ((nint)top, (nint)info.hwndFocus, pid);
    }

    private static bool SameFocus(Snapshot before)
    {
        var f = Focused();
        return f.top == before.Top && f.field == before.Focus && before.SameDocument;
    }

    public static nint Foreground => PInvoke.GetForegroundWindow();

    private Snapshot Inspect(Probe? probe = null,bool forSelection=false)
    {
        var (top, handle, pid) = Focused();
        var id = Guid.NewGuid();
        if (top == 0 || handle == 0)
            return new(Target.NoTarget("请先聚焦文字输入框。"), top, handle, "", -1, "", "");
        using var process = Process.GetProcessById((int)pid);
        string app = process.ProcessName;
        int limit = probe?.Limit(app) ?? 0;
        Snapshot Deny(string hint, Access mode = Access.Unavailable) =>
            new(new Target(id, app, mode, Hint: hint), top, handle, "", -1, "", "");
        if (app is "WindowsTerminal" or "conhost" or "LogonUI" or "CredentialUIBroker" or "Consent" ||
            !OrdinaryUserProcess(pid))
            return Deny("此处不接收辅助输入。", Access.Forbidden);
        Span<char> cls = stackalloc char[256];
        string name = new(cls[..PInvoke.GetClassName((HWND)handle, cls)]);
        bool native = name.Equals("Edit", StringComparison.OrdinalIgnoreCase)
            || name.StartsWith("WindowsForms10.EDIT.", StringComparison.OrdinalIgnoreCase);
        string identity = $"{pid}:{process.StartTime.Ticks}:{handle}";
        if (native)
        {
            long style = GetWindowLongPtrW(handle, -16);
            if ((style & 0x20) != 0 || Message(handle, 0xD2) != 0)
                return Deny("密码输入框不处理。", Access.Forbidden);
            if ((style & 0x800) != 0 || !PInvoke.IsWindowEnabled((HWND)handle))
                return Deny("输入框只读。", Access.ReadOnly);
            if (Composing(handle))
            {
                if (probe==null) return Deny("请先完成输入法选词。", Access.Forbidden);
                probe.Composing=true;
                limit=0;
            }
            if (probe != null) return InspectNativeCaret(probe, top, handle, identity, app, id, limit);
            return ReadNative(top, handle, identity, app, id);
        }

        var element = AutomationElement.FocusedElement;
        if (element is null || !element.Current.HasKeyboardFocus) return Deny("无法确认焦点。");
        if (element.Current.IsPassword) return Deny("密码输入框不处理。", Access.Forbidden);
        if (!element.Current.IsEnabled || (element.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) &&
                                         ((ValuePattern)vp).Current.IsReadOnly))
            return Deny("输入框只读。", Access.ReadOnly);
        var type = element.Current.ControlType;
        // A contenteditable root without an explicit textbox role can be a Group.
        // Require positive evidence of an editable selection, not just a readable text provider.
        bool group = type == ControlType.Group && element.Current.IsKeyboardFocusable;
        if ((!group && type != ControlType.Edit && type != ControlType.Document) ||
            !element.TryGetCurrentPattern(TextPattern.Pattern, out var tp))
            return Deny("控件没有提供可核对的选区。");
        var pattern=(TextPattern)tp;
        if (group && pattern.SupportedTextSelection==SupportedTextSelection.None)
            return Deny("控件没有提供可核对的选区。");
        var ranges = pattern.GetSelection();
        if (ranges.Length != 1) return Deny("请只选择一段文字。");
        var range = ranges[0];
        var readOnly=range.GetAttributeValue(TextPattern.IsReadOnlyAttribute);
        if (readOnly is true || group && readOnly is not false)
            return Deny("输入框只读。", Access.ReadOnly);
        identity += ":" + string.Join('.', element.GetRuntimeId());
        bool composing=Composing(handle,identity,element,probe);
        if (composing && probe==null) return Deny("请先完成输入法选词。", Access.Forbidden);
        if (probe != null)
        {
            // Empty paragraphs can span two provider positions without containing any text.
            bool empty = composing || range.CompareEndpoints(TextPatternRangeEndpoint.Start, range, TextPatternRangeEndpoint.End) == 0
                || (group && range.GetText(1).Length==0);
            probe.Composing=composing;
            probe.Bounds = element.Current.BoundingRectangle;
            if (!composing) probe.Caret = RectangleAt(range, empty);
            string suffix = empty && !composing && limit > 0 ? Tail(range, pattern.DocumentRange, limit) : "";
            return new(new Target(id, app, empty ? Access.Caret : Access.Selection), top, handle, identity,
                -1, suffix, "", range.Clone());
        }
        string selected = range.GetText(-1);
        var document = pattern.DocumentRange;
        var left = Side(range, document, true);
        var right = Side(range, document, false);
        if (Focused() != (top, handle, pid)) return Deny("输入位置已变化。");
        return new(new Target(id, app, selected.Length == 0 ? Access.Caret : Access.Selection, selected,
            app is "chrome" or "msedge" ? "网页可能按自身规则折叠空白。" : ""),
            top, handle, identity, -1, left, right, range.Clone())
        {
            Document = document,
            Mirrored = forSelection && element.Current.ClassName=="native-edit-context",
            Chromium = forSelection && element.Current.FrameworkId=="Chrome",
            // RichEdit has native replacement but UIA supplies its exact ranges and line boundaries.
            RichEdit = element.Current.NativeWindowHandle==(int)handle &&
                name.ToUpperInvariant() is "RICHEDIT20W" or "RICHEDIT50W" or "RICHEDITD2D" or "RICHEDITD2DPT"
        };
    }

    // After an IME commit a rich editor can expose several UIA positions at
    // the same text boundary. Inspect only the gap, never the whole document.
    private static bool SameTextRange(TextPatternRange first,TextPatternRange second)
    {
        if (first.Compare(second)) return true;
        return SameEdge(first,second,TextPatternRangeEndpoint.Start) &&
               SameEdge(first,second,TextPatternRangeEndpoint.End);

        static bool SameEdge(TextPatternRange a,TextPatternRange b,TextPatternRangeEndpoint edge)
        {
            int order=a.CompareEndpoints(edge,b,edge);
            if (order==0) return true;
            if (order>0) (a,b)=(b,a);
            var gap=a.Clone();
            if (edge==TextPatternRangeEndpoint.End)
                gap.MoveEndpointByRange(TextPatternRangeEndpoint.Start,a,edge);
            gap.MoveEndpointByRange(TextPatternRangeEndpoint.End,b,edge);
            return gap.GetText(2).Length==0 && gap.GetChildren().Length==0;
        }
    }

    // Some providers let character movement escape a nested editor into the
    // surrounding page. Clamp before reading, without fetching document text.
    private static void Extend(TextPatternRange range,TextPatternRange document,int count)
    {
        var edge=count<0 ? TextPatternRangeEndpoint.Start : TextPatternRangeEndpoint.End;
        range.MoveEndpointByUnit(edge,TextUnit.Character,count);
        int order=range.CompareEndpoints(edge,document,edge);
        if (count<0 ? order<0 : order>0) range.MoveEndpointByRange(edge,document,edge);
    }

    private static string Side(TextPatternRange range, TextPatternRange document, bool left)
    {
        var side = range.Clone();
        var edge = left ? TextPatternRangeEndpoint.Start : TextPatternRangeEndpoint.End;
        var other = left ? TextPatternRangeEndpoint.End : TextPatternRangeEndpoint.Start;
        side.MoveEndpointByRange(other, range, edge);
        Extend(side, document, left ? -Context : Context);
        return side.GetText(-1);
    }

    private static unsafe Snapshot ReadNative(nint top, nint hwnd, string identity, string app, Guid id)
    {
        int a = 0, b = 0;
        Message(hwnd, 0xB0, (nuint)(&a), (nint)(&b)); // EM_GETSEL returns UTF-16 offsets.
        if (a < 0 || b < a) throw new InvalidOperationException();
        int cap = checked(Math.Min((int)Message(hwnd, 0xE), b + Context) + 1);
        var text = new char[cap];
        fixed (char* p = text)
        {
            int count = (int)Message(hwnd, 0xD, (nuint)cap, (nint)p);
            if (count < b || count >= cap) throw new InvalidOperationException();
            string selected = new(text, a, b - a);
            return new(new Target(id, app, b == a ? Access.Caret : Access.Selection, selected), top, hwnd,
                identity, a, new string(text, Math.Max(0, a - Context), Math.Min(Context, a)), new string(text, b, count - b));
        }
    }

    private static nint Message(nint handle, uint message, nuint w = 0, nint l = 0)
    {
        if (SendMessageTimeoutW(handle, message, w, l, 2, 700, out nint result) == 0)
            throw new TimeoutException("目标控件未响应。");
        return result;
    }

    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static extern nint GetWindowLongPtrW(nint hwnd, int index);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern nint SendMessageTimeoutW(nint hwnd, uint msg, nuint w, nint l, uint flags, uint ms, out nint result);

    public void Dispose()
    {
        queue.CompleteAdding();
        worker.Join(1000);
    }
}
