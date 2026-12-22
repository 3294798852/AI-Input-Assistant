using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Threading;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.Foundation;

namespace InputAssistant.Windows;

public sealed partial class Targets
{
    private sealed record Anchor(Applied Entry, int Length, uint ProcessId, uint ThreadId);

    public async Task<IDisposable?> WatchLastAsync(Action<string,string> suggest)
    {
        var anchor = await Run<Anchor?>(() =>
        {
            if (last is not { } entry || !entry.After.Native || !SameFocus(entry.After)) return null;
            try
            {
                var h = entry.After.Focus;
                uint tid = PInvoke.GetWindowThreadProcessId((HWND)h,out uint pid);
                if (tid==0 || pid==0 || NativeSpan(h,entry.Start,entry.Written.Length)!=entry.Written) return null;
                return new Anchor(entry,(int)Message(h,0xE),pid,tid);
            }
            catch (Exception e) when (IsHostError(e)) { return null; }
        });
        if (anchor==null || !SameFocus(anchor.Entry.After)) return null;
        return new CorrectionWatch(this,anchor,suggest);
    }

    private (bool Continue,string? Before,string? After) CompareRecent(Anchor anchor)
    {
        var entry = anchor.Entry;
        var after = entry.After;
        if (entry!=last || !SameFocus(after)) return default;
        try
        {
            if (Composing(after.Focus,true)) return (true,null,null);
            var state = Inspect();
            if (!state.Target.Writable || state.Identity!=after.Identity) return default;
            int delta = (int)Message(after.Focus,0xE)-anchor.Length;
            int length = entry.Written.Length+delta;
            if (length<0 || Math.Abs(delta)>16 || state.Start<entry.Start ||
                state.Start+state.Target.Text.Length>entry.Start+length) return default;
            var left = entry.LeftBoundary;
            var right = after.Right;
            string segment = NativeSpan(after.Focus,entry.Start-left.Length,left.Length+length+right.Length);
            if (!segment.StartsWith(left,StringComparison.Ordinal) || !segment.EndsWith(right,StringComparison.Ordinal))
                return default;
            string current = segment.Substring(left.Length,length);
            if (current==entry.Written) return (true,null,null);
            if (state.Target.Access!=Access.Caret) return (true,null,null);
            var diff = Differences.Between(entry.Written,current);
            if (diff.Count!=1 || Signals.Term(entry.Written,current,diff[0]) is not { } pair)
                return default;
            return (false,pair.From,pair.To);
        }
        catch (Exception e) when (IsHostError(e)) { return default; }
    }

    private sealed class CorrectionWatch : IDisposable
    {
        private readonly Targets owner;
        private readonly Anchor anchor;
        private readonly Action<string,string> callback;
        private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(125) };
        private readonly Stopwatch age=Stopwatch.StartNew();
        private readonly WinEvent handler;
        private nint subscription;
        private long? changed;
        private bool reading;

        internal CorrectionWatch(Targets owner,Anchor anchor,Action<string,string> callback)
        {
            this.owner=owner;
            this.anchor=anchor;
            this.callback=callback;
            handler=OnEvent;
            // Out-of-context accessibility events from this thread and this field only.
            subscription=SetWinEventHook(0x8005,0x800E,0,handler,anchor.ProcessId,anchor.ThreadId,0);
            if (subscription==0) return;
            timer.Tick+=Tick;
            timer.Start();
        }
        private void OnEvent(nint hook,uint evt,nint window,int obj,int child,uint tid,uint time)
        {
            if (window!=anchor.Entry.After.Focus) return;
            if (evt==0x800E || evt==0x800B && obj==-8) changed=age.ElapsedMilliseconds;
        }
        private async void Tick(object? sender,EventArgs args)
        {
            if (age.Elapsed.TotalSeconds>=15 || !SameFocus(anchor.Entry.After)) { Dispose(); return; }
            if (reading || changed==null || age.ElapsedMilliseconds-changed<375) return;
            changed=null;
            reading=true;
            var result=await owner.Run(()=>owner.CompareRecent(anchor));
            reading=false;
            if (subscription==0 || changed!=null || result.Continue) return;
            Dispose();
            if (result.Before!=null && result.After!=null && SameFocus(anchor.Entry.After))
                callback(result.Before,result.After);
        }
        public void Dispose()
        {
            timer.Stop();
            timer.Tick-=Tick;
            if (subscription!=0) UnhookWinEvent(subscription);
            subscription=0;
        }
        private delegate void WinEvent(nint hook,uint evt,nint window,int obj,int child,uint tid,uint time);
        [DllImport("user32.dll")] private static extern nint SetWinEventHook(uint min,uint max,nint module,
            WinEvent handler,uint pid,uint tid,uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(nint hook);
    }
}
