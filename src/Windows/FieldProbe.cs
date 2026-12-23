using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

namespace InputAssistant.Windows;

// Screen coordinates are physical pixels. UIA objects never leave the target worker.
public sealed record InputField(string App, string Identity, nint Top, nint Focus, Access Access,
    Rect Bounds, Rect Caret, int Position, string Tail);

public sealed partial class Targets
{
    private sealed class Probe(Func<string,int> limit)
    {
        public Func<string,int> Limit { get; } = limit;
        public Rect Bounds = Rect.Empty;
        public Rect Caret = Rect.Empty;
    }

    private (InputField Field, Snapshot Mark)? observed;

    // Unlike CaptureAsync, this does not claim the current commit or invalidate undo.
    public Task<InputField?> ProbeAsync(Func<string,int>? tailLimit = null) => Run<InputField?>(() =>
    {
        observed = null;
        var probe = new Probe(tailLimit ?? (_ => 0));
        try
        {
            var mark = Inspect(probe);
            if (!mark.Target.Writable || !SameFocus(mark)) return null;
            var field = new InputField(mark.Target.App,mark.Identity,mark.Top,mark.Focus,mark.Target.Access,
                probe.Bounds,probe.Caret,mark.Start,mark.Left);
            observed = (field,mark);
            return field;
        }
        catch (Exception e) when (IsHostError(e)) { return null; }
    });

    public Task<Target> SelectSuffixAsync(InputField field, string typed) => Run(() =>
    {
        var missing = Target.NoTarget("短名或输入位置已变化。");
        if (typed.Length==0 || field.Access!=Access.Caret || observed is not { } seen ||
            !ReferenceEquals(field,seen.Field) || !field.Tail.EndsWith(typed,StringComparison.Ordinal) ||
            !SameFocus(seen.Mark)) return missing;
        try
        {
            var now = Inspect();
            if (now.Identity!=field.Identity || now.Target.Access!=Access.Caret || now.Start!=field.Position ||
                (now.Range!=null && !now.Range.Compare(seen.Mark.Range!))) return missing;
            var range = now.Native ? null : RangeBehind(now.Range!,typed);
            int start = now.Native ? now.Start-typed.Length : -1;
            if (now.Native ? start<0 : range==null) return missing;
            return SelectRange(now,start,typed,range,missing);
        }
        catch (Exception e) when (IsHostError(e)) { return missing; }
    });

    private static string Tail(TextPatternRange caret,int limit)
    {
        var part = caret.Clone();
        part.MoveEndpointByUnit(TextPatternRangeEndpoint.Start,TextUnit.Character,-limit);
        // A provider may use a coarser text unit, or count a surrogate pair as one character.
        string text = part.GetText(limit+1);
        if (text.Length<=limit) return text;
        if (limit<=1) return "";
        part = caret.Clone();
        part.MoveEndpointByUnit(TextPatternRangeEndpoint.Start,TextUnit.Character,-(limit-1));
        text=part.GetText(limit+1);
        return text.Length<=limit ? text : "";
    }

    private static Rect RectangleAt(TextPatternRange range,bool empty)
    {
        var segment = range.Clone();
        if (empty) segment.MoveEndpointByUnit(TextPatternRangeEndpoint.Start,TextUnit.Character,-1);
        var boxes = segment.GetBoundingRectangles();
        if (boxes.Length==0) return Rect.Empty;
        var box = boxes[^1];
        return empty && !box.IsEmpty ? new Rect(box.Right,box.Top,1,box.Height) : box;
    }

    private static unsafe Snapshot InspectNativeCaret(Probe probe,nint top,nint handle,string identity,string app,
        Guid id,int limit)
    {
        int start=0,end=0;
        Message(handle,0xB0,(nuint)(&start),(nint)(&end));
        if (start<0 || end<start) throw new InvalidOperationException();
        if (GetWindowRect(handle,out var bounds) && bounds.Right>bounds.Left && bounds.Bottom>bounds.Top)
            probe.Bounds=new Rect(bounds.Left,bounds.Top,bounds.Right-bounds.Left,bounds.Bottom-bounds.Top);
        var info=new GUITHREADINFO { cbSize=(uint)Marshal.SizeOf<GUITHREADINFO>() };
        if (PInvoke.GetGUIThreadInfo(0,ref info) && (nint)info.hwndCaret==handle)
        {
            var p=new System.Drawing.Point(info.rcCaret.left,info.rcCaret.top);
            if (ClientToScreen(handle,ref p))
                probe.Caret=new Rect(p.X,p.Y,1,Math.Max(1,info.rcCaret.bottom-info.rcCaret.top));
        }
        string suffix="";
        if (limit>0 && start==end && start>0)
        {
            if (start<=limit) suffix=NativeSpan(handle,0,start);
            else
            {
                var element=AutomationElement.FromHandle(handle);
                if (element.TryGetCurrentPattern(TextPattern.Pattern,out var pattern) &&
                    ((TextPattern)pattern).GetSelection() is [var range] &&
                    range.CompareEndpoints(TextPatternRangeEndpoint.Start,range,TextPatternRangeEndpoint.End)==0)
                    suffix=Tail(range,limit);
            }
        }
        return new(new Target(id,app,start==end ? Access.Caret : Access.Selection),top,handle,identity,start,suffix,"");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Box bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window,ref System.Drawing.Point point);
}
