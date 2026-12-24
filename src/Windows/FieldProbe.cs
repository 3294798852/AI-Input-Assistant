using System.Runtime.InteropServices;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.WindowsAndMessaging;
using UIA = Windows.Win32.UI.Accessibility;

namespace InputAssistant.Windows;

// Screen coordinates are physical pixels. UIA objects never leave the target worker.
public sealed record InputField(string App, string Identity, nint Top, nint Focus, Access Access,
    Rect Bounds, Rect Caret, int Position, string Tail, int? Advance=null, bool Composing=false);

public sealed partial class Targets
{
    private sealed class Probe(Func<string,int> limit)
    {
        public Func<string,int> Limit { get; } = limit;
        public UIA.IUIAutomationElement? Element;
        public bool WatchComposition;
        public bool Composing;
        public Rect Bounds = Rect.Empty;
        public Rect Caret = Rect.Empty;
    }

    private (InputField Field, Snapshot Mark)? observed, beforeCaretMove;
    // An identical late notification may complete while a click is already queued.
    // Bind the click to the exact snapshot that produced the visible suggestion.
    private readonly ConditionalWeakTable<InputField,Snapshot> anchors=new();
    private (UIA.IUIAutomationElement Element,string Identity,TextEvents Handler,CompositionWatch? Ime)? subscription;
    public event Action<string,FieldChange>? FieldChanged;

    private static readonly UIA.UIA_EVENT_ID[] fieldEvents=
        [UIA.UIA_EVENT_ID.UIA_Text_TextChangedEventId,UIA.UIA_EVENT_ID.UIA_Text_TextSelectionChangedEventId];

    [ComVisible(true)]
    private sealed class TextEvents(Action<FieldChange> changed,CompositionWatch? ime) : UIA.IUIAutomationEventHandler
    {
        public void HandleAutomationEvent(UIA.IUIAutomationElement sender,UIA.UIA_EVENT_ID id)
        {
            bool text=id==UIA.UIA_EVENT_ID.UIA_Text_TextChangedEventId;
            if (text) ime?.TextChanged();
            changed(text ? FieldChange.Text : FieldChange.Selection);
        }
    }

    // Selection can change without caret movement. Use the same native UIA client
    // as composition events: managed handler removal can block the next focus probe.
    private void WatchField(Snapshot? mark,Probe? probe=null)
    {
        if (subscription?.Identity==mark?.Identity) return;
        if (subscription is { } old)
        {
            subscription=null;
            old.Ime?.Dispose();
            foreach (var id in fieldEvents)
                try { AutomationClient.RemoveAutomationEventHandler(id,old.Element,old.Handler); }
                catch (Exception e) when (IsHostError(e)) { }
        }
        if (mark==null || FieldChanged==null) return;
        string identity=mark.Identity;
        try
        {
            var element=probe?.Element ?? (mark.Native ? AutomationClient.ElementFromHandle((HWND)mark.Focus)
                : AutomationClient.GetFocusedElement());
            if (element==null) return;
            void Changed(FieldChange change) => FieldChanged?.Invoke(identity,change);
            var ime=probe?.WatchComposition==true ? CompositionWatch.Attach(element,Changed) : null;
            var handler=new TextEvents(Changed,ime);
            subscription=(element,identity,handler,ime);
            foreach (var id in fieldEvents)
                AutomationClient.AddAutomationEventHandler(id,element,UIA.TreeScope.TreeScope_Element,null,handler);
        }
        catch (Exception e) when (IsHostError(e)) { }
    }

    public Task ReleaseProbeAsync() => Run(()=> { observed=beforeCaretMove=null; anchors.Clear(); WatchField(null); return true; });

    // Unlike CaptureAsync, this does not claim the current commit or invalidate undo.
    public Task<InputField?> ProbeAsync(Func<string,int>? tailLimit = null,bool caretEvent=false) => Run<InputField?>(() =>
    {
        var prior=observed;
        var origin=beforeCaretMove;
        observed=beforeCaretMove=null;
        var probe = new Probe(tailLimit ?? (_ => 0));
        try
        {
            var mark = Inspect(probe);
            if (!mark.Target.Writable || !SameFocus(mark)) { WatchField(null); return null; }
            WatchField(mark,probe);
            // A renderer can publish the new caret before the corresponding text change.
            // Keep the preceding position for that next probe only. A caret event
            // by itself must not trigger a candidate.
            if (!probe.Composing && prior is { } last && last.Field.Identity==mark.Identity &&
                mark.Target.Access==Access.Caret && last.Field.Access==Access.Caret)
            {
                bool moved=mark.Native ? last.Field.Position!=mark.Start : last.Field.Caret!=probe.Caret;
                if (caretEvent && moved) beforeCaretMove=last;
                if (!caretEvent && mark.Left.Length>0 && !moved && origin!=null) prior=origin;
            }
            int? advance=null;
            if (mark.Left.Length>0 && prior is { } before && before.Mark.Identity==mark.Identity)
            {
                if (mark.Native) advance=mark.Start-before.Mark.Start;
                else if (before.Mark.Range!=null)
                {
                    try
                    {
                        var previous=before.Mark.Range.Clone();
                        int order=previous.CompareEndpoints(TextPatternRangeEndpoint.Start,mark.Range!,TextPatternRangeEndpoint.Start);
                        if (order<0)
                        {
                            previous.MoveEndpointByRange(TextPatternRangeEndpoint.End,mark.Range!,TextPatternRangeEndpoint.Start);
                            advance=previous.GetText(mark.Left.Length).Length;
                        }
                        else if (order>0 || before.Field.Caret==probe.Caret) advance=order>0 ? -1 : 0;
                    }
                    catch (Exception e) when (IsHostError(e)) { } // Some providers detach the old range at insertion.
                }
            }
            var field = new InputField(mark.Target.App,mark.Identity,mark.Top,mark.Focus,mark.Target.Access,
                probe.Bounds,probe.Caret,mark.Start,mark.Left,advance,probe.Composing);
            // Preedit positions are temporary. Compare a commit with the last committed caret.
            observed = probe.Composing ? prior : (field,mark);
            if (field.Tail.Length>0) anchors.Add(field,mark with { Caption=FieldEvents.Caption(mark.Top) });
            return field;
        }
        catch (Exception e) when (IsHostError(e)) { WatchField(null); return null; }
    });

    public Task<Target> SelectSuffixAsync(InputField field, string typed,string? replacement=null,
        CancellationToken cancellation=default) => Run(() =>
    {
        var missing = Target.NoTarget("短名或输入位置已变化。");
        if (typed.Length==0 || field.Access!=Access.Caret || !anchors.TryGetValue(field,out var mark) ||
            !field.Tail.EndsWith(typed,StringComparison.Ordinal)) return missing;
        anchors.Remove(field);
        try
        {
            var now=SelectionCaret(mark,cancellation);
            if (now==null) return missing;
            if (now.Range!=null && !SameTextRange(now.Range,mark.Range!)) { LastMismatch="caret-range"; return missing; }
            if (replacement!=null && ContentIssue(now,replacement) is string issue) return Target.NoTarget(issue);
            int start = now.Native ? now.Start-typed.Length : -1;
            if (now.Native && start<0) return missing;
            return SelectRange(now,start,typed,null,missing,cancellation);
        }
        catch (Exception e) when (IsHostError(e)) { LastMismatch="suffix-"+e.GetType().Name; return missing; }
    });

    private static string Tail(TextPatternRange caret,TextPatternRange document,int limit)
    {
        var part = caret.Clone();
        Extend(part,document,-limit);
        // A provider may use a coarser text unit, or count a surrogate pair as one character.
        string text = part.GetText(limit+1);
        if (text.Length<=limit) return text;
        if (limit<=1) return "";
        part = caret.Clone();
        Extend(part,document,-(limit-1));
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
                if (element.TryGetCurrentPattern(TextPattern.Pattern,out var pattern) && pattern is TextPattern text &&
                    text.GetSelection() is [var range] &&
                    range.CompareEndpoints(TextPatternRangeEndpoint.Start,range,TextPatternRangeEndpoint.End)==0)
                    suffix=Tail(range,text.DocumentRange,limit);
            }
        }
        return new(new Target(id,app,probe.Composing || start==end ? Access.Caret : Access.Selection),top,handle,identity,start,suffix,"");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Box { public int Left,Top,Right,Bottom; }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(nint window,out Box bounds);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(nint window,ref System.Drawing.Point point);
}
