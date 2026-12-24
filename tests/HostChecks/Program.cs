using InputAssistant.Core;
using InputAssistant.Windows;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace InputAssistant.HostChecks;

// Dedicated synthetic editor. No test is allowed to write to an unrelated window.
internal static partial class Program
{
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]
    private static extern nint FindWindowW(string? kind,string title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint window);
    private static bool ToolbarVisible() => IsWindowVisible(FindWindowW(null,"快捷输入 · 输入助手"));

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--model") && args.Contains("--offline")) return LocalFixture(args).GetAwaiter().GetResult();
        if (args.Contains("--serve")) return Controlled.Serve().GetAwaiter().GetResult();
        if (args.Contains("--lifecycle")) return Lifecycle().GetAwaiter().GetResult();
        if (args.Contains("--notepad")) return Task.Run(()=>NotepadCheck(args.Contains("--multiline"))).GetAwaiter().GetResult();
        if (args.Contains("--code")) return CodeCheck().GetAwaiter().GetResult();
        if (args.Contains("--speech")) return SpeechChecks().GetAwaiter().GetResult();
        if (args.Contains("--workflow")) return Workflow(args);
        if (args.Contains("--isolated-clipboard")) return CheckClipboard();
        if (args.Length != 0 && args[0] == "probe")
            return Probe(args.Contains("commit"),args.Contains("suffix"),args.Contains("moved"),args.Contains("outside")).GetAwaiter().GetResult();
        Forms.Application.EnableVisualStyles();
        using var host = new Forms.Form { Text = "InputAssistant / 临时测试编辑器", Width = 560, Height = 270,
            StartPosition = Forms.FormStartPosition.CenterScreen };
        using var boxes = new Forms.FlowLayoutPanel { Dock = Forms.DockStyle.Fill, Padding = new Forms.Padding(10) };
        host.Controls.Add(boxes);
        var edit = Add("蓝图🧭蓝图 Done");
        var neighbor = Add(edit.Text);
        var read = Add("只读文字");
        read.ReadOnly = true;
        var secret = Add("synthetic");
        secret.UseSystemPasswordChar = true;
        using var targets = new Targets();
        int code = 1;
        host.Shown += async (_, _) =>
        {
            try
            {
                host.Text = "InputAssistant / 点击测试窗口开始临时输入检查";
                await Task.Yield();
                host.Activate();
                var stop = DateTime.UtcNow.AddSeconds(args.Contains("--wait") ? 100 : 4);
                while (Targets.Foreground != host.Handle && DateTime.UtcNow < stop)
                    await Task.Delay(80);
                Check(Targets.Foreground == host.Handle, "P0 host focused");
                edit.Focus();
                edit.Select(4, 2);
                if (args.Contains("--resident"))
                {
                    // A separate installed assistant must discover these fields without a Refresh call.
                    await Task.Delay(180); // Finish the activation click before changing fields.
                    var elapsed=System.Diagnostics.Stopwatch.StartNew();
                    using var observer=new FieldEvents();
                    FieldChange signals=FieldChange.None;
                    observer.Changed+=signal=>signals|=signal;
                    async Task Observe(Forms.TextBox field,bool expected)
                    {
                        signals=FieldChange.None;
                        if (!field.Focus()) throw new InvalidOperationException("Failed to focus the synthetic control.");
                        var started=elapsed.ElapsedMilliseconds;
                        bool AtField() => GetWindowRect(FindWindowW(null,"快捷输入 · 输入助手"),out var bar) &&
                            GetWindowRect(field.Handle,out var box) && Math.Abs(bar.Bottom-box.Top)<=box.Bottom-box.Top;
                        await Until(()=>ToolbarVisible()==expected && (!expected || AtField()) && field.Focused && Targets.Foreground==host.Handle,
                            ()=>$"expected toolbar={expected}, visible={ToolbarVisible()}, focused={field.Focused}, foreground={Targets.Foreground==host.Handle}, exact={Targets.Focused().field==field.Handle}, events={signals}");
                        Console.WriteLine($"PASS resident toolbar={expected} elapsed={elapsed.ElapsedMilliseconds-started}ms");
                    }
                    await Observe(edit,true);
                    await Observe(secret,false);
                    await Observe(neighbor,true);
                    await Observe(read,false);
                    await Observe(edit,true);
                    code=0;
                    return;
                }
                await Task.Yield();
                var a = await targets.CaptureAsync();
                Check(a.Access == Access.Selection && a.Text == "蓝图" && await targets.IsCurrentAsync(a),
                    "P0 native selection", a);
                neighbor.Focus();
                neighbor.Select(4,2);
                Check(!await targets.IsCurrentAsync(a), "P0 different field");
                read.Focus();
                Check((await targets.CaptureAsync()).Access == Access.ReadOnly, "P0 read-only");
                secret.Focus();
                var restricted = await targets.CaptureAsync();
                Check(restricted.Access == Access.Forbidden && restricted.Text == "", "W08 password", restricted);
                if (args.Contains("--suffix"))
                {
                    Check(await targets.ProbeAsync(_=>2)==null,"R0 password probe refused");
                    edit.Focus();
                    edit.Select(6,0);
                    var here = await targets.ProbeAsync(_=>2);
                    Check(here is {Tail:"蓝图", Position:6} && !here.Bounds.IsEmpty,
                        $"R0 bounded tail (length={here?.Tail.Length}, position={here?.Position})");
                    edit.Select(2,0);
                    Check(!(await targets.SelectSuffixAsync(here!,"蓝图")).Writable,"R0 moved to identical word");
                    edit.Select(6,0);
                    var freshField = await targets.ProbeAsync(_=>2);
                    var selection = await targets.SelectSuffixAsync(freshField!,"蓝图");
                    Check(selection.Text=="蓝图" && (await targets.CommitAsync(selection,"已通过")).Success &&
                        edit.Text=="蓝图🧭已通过 Done","R0 replace only second word");
                    await targets.ProbeAsync();
                    Check((await targets.UndoAsync()).Success && edit.Text==neighbor.Text,"R0 probe keeps undo");
                    using var events = new FieldEvents();
                    var changed=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    events.Changed+=reason=>{ if (reason.HasFlag(FieldChange.Text)) changed.TrySetResult(); };
                    edit.SelectedText="新";
                    await changed.Task.WaitAsync(TimeSpan.FromSeconds(2));
                    Check((await targets.ProbeAsync(_=>2))?.Tail=="图新","R0 observe a committed edit");
                    code=0;
                    return;
                }
                edit.Focus();
                edit.Select(4,0);
                var caret = await targets.CaptureAsync();
                Check(caret.Access == Access.Caret, "P0 native caret", caret);
                using (var panel = new Forms.Form { Text = "InputAssistant 测试面板" })
                {
                    panel.Show();
                    panel.Activate();
                    await Task.Yield();
                    Check(Targets.Foreground == panel.Handle, "W03 panel active");
                    bool restored = await targets.RestoreFocusAsync(caret, panel.Handle);
                    Check(restored, $"W03 return from panel (host active={Targets.Foreground==host.Handle}, field focused={edit.Focused})");
                }
                if (args.Contains("--focus")) { code = 0; return; }
                if (args.Contains("--observe"))
                {
                    edit.Text="前文   尾段";
                    edit.Select(3,0);
                    var here=await targets.CaptureAsync();
                    Check((await targets.CommitAsync(here,"蓝图软件")).Success, "M10 verified range");
                    var found=new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    using var observation=await targets.WatchLastAsync((from,to)=>found.TrySetResult(from+"→"+to));
                    edit.Select(4,1);
                    edit.SelectedText="途";
                    Check(await found.Task.WaitAsync(TimeSpan.FromSeconds(3))=="蓝图软件→蓝途软件",
                        "M10 bounded correction suggestion without learning");
                    code=0;
                    return;
                }
                var saved = edit.Text;
                var inserted = await targets.CommitAsync(caret, "版本 v2.1");
                Check(inserted.Success && edit.Text == saved.Insert(4, "版本 v2.1"), "W01 insert and read back");
                Check((await targets.UndoAsync()).Success && edit.Text == saved, "W01 undo");
                edit.Select(4, 2);
                var second = await targets.CaptureAsync();
                var results = await Task.WhenAll(targets.CommitAsync(second, "蓝途"), targets.CommitAsync(second, "蓝途"));
                Check(results.Count(x => x.Success) == 1 && edit.Text == "蓝图🧭蓝途 Done", "W02 W07 same length, double click");
                Check((await targets.UndoAsync()).Success && edit.Text == saved, "W02 replacement undo");
                edit.Select(4, 2);
                var intent = await targets.CaptureAsync();
                neighbor.Focus();
                neighbor.Select(4, 2);
                Check((await targets.CommitAsync(intent, "X")).State == WriteState.NotWritten &&
                      edit.Text == saved && neighbor.Text == saved, "W03 different field refuses stale write");
                edit.Focus();
                edit.Select(0, 2);
                Check(!(await targets.CommitAsync(intent, "X")).Success && edit.Text == saved, "W04 moved selection");
                var cancel = await targets.CaptureAsync();
                Check(!(await targets.CommitAsync(cancel, "X", new CancellationToken(true))).Success &&
                      edit.Text == saved, "W06 cancellation");
                var fresh = await targets.CaptureAsync();
                Check((await targets.CommitAsync(fresh, "蓝途")).Success, "W06 next task");
                edit.SelectedText = "新";
                Check(!(await targets.UndoAsync()).Success && edit.Text.StartsWith("蓝途新", StringComparison.Ordinal),
                    "W07 no rollback over newer changes");
                edit.Text = saved;
                edit.Select(4, 2);
                var clipped = await targets.CaptureAsync();
                edit.MaxLength = saved.Length;
                var partial = await targets.CommitAsync(clipped, "测试截断");
                Check(partial.State == WriteState.Unknown && !(await targets.CommitAsync(clipped,"重复")).Success,
                    "W07 truncated native write not retried");
                code = 0;
            }
            catch (Exception error) { Console.Error.WriteLine(error); }
            finally { host.Close(); }
        };
        Forms.Application.Run(host);
        return code;

        Forms.TextBox Add(string text)
        {
            var box = new Forms.TextBox { Width = 485, Text = text, Font = new Font("Microsoft YaHei UI", 13) };
            boxes.Controls.Add(box);
            return box;
        }
    }

    private static async Task<int> Probe(bool write,bool suffix,bool moved,bool outside)
    {
        using var targets = new Targets();
        var title = new System.Text.StringBuilder(128);
        var stop = DateTime.UtcNow.AddSeconds(3);
        Target target;
        do
        {
            GetWindowTextW(Targets.Foreground, title, title.Capacity);
            if (!title.ToString().Contains("InputAssistant 临时测试", StringComparison.Ordinal))
            {
                if (DateTime.UtcNow >= stop) return 4;
                await Task.Delay(60);
                target = Target.NoTarget("waiting");
                continue;
            }
            if (suffix)
            {
                var here=await targets.ProbeAsync(_=>2);
                if (here is { Tail:"蓝图", App:"chrome" or "msedge" })
                {
                    if (moved)
                    {
                        if ((await targets.ProbeAsync(_=>24))?.Tail!="蓝图和蓝图")
                            throw new InvalidOperationException("Text outside the editor entered the candidate prefix.");
                        Console.WriteLine("MOVE");
                        await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
                        var other=await targets.ProbeAsync(_=>2);
                        Check(other is { Tail:"蓝图" } && here.Identity==other.Identity && other.Caret.Left<here.Caret.Left,
                            "same text at a different caret in the same editor");
                        Check(!(await targets.SelectSuffixAsync(here,"蓝图")).Writable,"reject stale candidate at identical text");
                        return 0;
                    }
                    target=await targets.SelectSuffixAsync(here,"蓝图");
                }
                else target=Target.NoTarget($"probe {here?.Access} length={here?.Tail.Length}");
            }
            else target = await targets.CaptureAsync();
            if (target.Access == Access.Selection) break;
            await Task.Delay(50);
        } while (DateTime.UtcNow < stop);
        if (target.Hint == "waiting") return 4;
        bool ok = target is { Access: Access.Selection, Text: "蓝图" } && await targets.IsCurrentAsync(target);
        Console.WriteLine($"Probe {target.App} {target.Access} selected={target.Text.Length} correct={ok} {target.Hint}");
        if (ok && write && target.App is "chrome" or "msedge")
        {
            var applied = await targets.CommitAsync(target, "蓝途");
            Console.WriteLine($"{applied.State} {applied.Detail} {targets.ClipboardWarning} {targets.LastMismatch}");
            if (!applied.Success) return 2;
            if (outside)
            {
                Console.WriteLine("OUTSIDE");
                await Console.In.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(5));
            }
            await Task.Delay(180);
            var undo = await targets.UndoAsync();
            Console.WriteLine($"{undo.State} {undo.Detail} {targets.LastMismatch}");
            return undo.Success ? 0 : 3;
        }
        return ok ? 0 : 1;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetWindowTextW(nint window, System.Text.StringBuilder title, int capacity);

    private static void Check(bool ok, string name, Target? target = null)
    {
        if (!ok) throw new InvalidOperationException($"FAIL {name}: {target?.App} {target?.Access} {target?.Hint}");
        Console.WriteLine("PASS " + name);
    }
}
