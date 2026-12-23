using System.Runtime.InteropServices;
using System.Text;

namespace InputAssistant.Windows;

[Flags]
public enum FieldChange { None=0, Focus=1, Text=2, Selection=4, Layout=8, Context=16 }

// Installed on the dispatcher's thread. The callback forwards metadata only.
// Text, caret and navigation notifications are scoped to the foreground process.
public sealed class FieldEvents : IDisposable
{
    private readonly WinEvent handler;
    private readonly nint activation;
    private nint events;
    private uint process;
    private nint top, focus;
    private int caption;
    public event Action<FieldChange>? Changed;

    public FieldEvents()
    {
        handler=Note;
        activation=SetWinEventHook(3,3,0,handler,0,0,0);
        Follow();
    }

    public void Follow()
    {
        (top,focus,uint pid)=Targets.Focused();
        caption=Caption(top);
        if (pid==process) return;
        if (events!=0) UnhookWinEvent(events);
        process=pid;
        events=pid==0 ? 0 : SetWinEventHook(0x8005,0x8014,0,handler,pid,0,0);
    }

    private void Note(nint hook,uint type,nint window,int obj,int child,uint thread,uint time)
    {
        if (window==0) return;
        if (type==3)
        {
            Follow();
            Changed?.Invoke(FieldChange.Focus);
            return;
        }
        if (hook!=events || top!=Targets.Foreground) return;
        if (type==0x8005)
        {
            var active=Targets.Focused();
            if (active.top!=top || (window!=active.field && window!=top)) return;
            focus=active.field;
            Changed?.Invoke(FieldChange.Focus);
            return;
        }
        if (type==0x8006 && obj!=-8)
        {
            Changed?.Invoke(FieldChange.Context);
            return;
        }
        if (window!=focus && window!=top) return;
        if (type==0x800C && window==top && obj==0)
        {
            var next=Caption(top);
            if (next!=caption) Changed?.Invoke(FieldChange.Context);
            caption=next;
            return;
        }
        var what=type switch
        {
            0x800E => FieldChange.Text,
            0x8014 => FieldChange.Selection,
            0x800B when obj==-8 => FieldChange.Selection,
            0x800B when obj==0 => FieldChange.Layout,
            _ => FieldChange.None
        };
        if (what!=FieldChange.None) Changed?.Invoke(what);
    }

    // Dirty markers are a result of writing, not a switch to another document.
    // Retain only a local comparison value, never the window title.
    internal static int Caption(nint top)
    {
        if (top==0) return 0;
        var value=new StringBuilder(GetWindowTextLengthW(top)+1);
        GetWindowTextW(top,value,value.Capacity);
        return value.ToString().TrimStart('*','●','•',' ').GetHashCode(StringComparison.Ordinal);
    }

    [DllImport("user32.dll")] private static extern int GetWindowTextLengthW(nint window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] private static extern int GetWindowTextW(nint window,StringBuilder text,int size);

    public void Dispose()
    {
        if (events!=0) UnhookWinEvent(events);
        events=0;
        UnhookWinEvent(activation);
    }

    internal delegate void WinEvent(nint hook,uint evt,nint window,int obj,int child,uint tid,uint time);
    [DllImport("user32.dll")] internal static extern nint SetWinEventHook(uint min,uint max,nint module,
        WinEvent handler,uint pid,uint tid,uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(nint hook);
}
