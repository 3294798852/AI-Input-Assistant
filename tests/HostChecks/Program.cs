using InputAssistant.Core;
using InputAssistant.Windows;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace InputAssistant.HostChecks;

// Dedicated synthetic editor. No test is allowed to write to an unrelated window.
internal static partial class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 0 && args[0] == "probe")
            return Probe().GetAwaiter().GetResult();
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
                edit.Focus();
                edit.Select(4,0);
                var caret = await targets.CaptureAsync();
                Check(caret.Access == Access.Caret, "P0 native caret", caret);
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

    private static async Task<int> Probe()
    {
        using var targets = new Targets();
        var target = await targets.CaptureAsync();
        bool ok = target is { Access: Access.Selection, Text: "蓝图" } && await targets.IsCurrentAsync(target);
        Console.WriteLine($"Probe {target.App} {target.Access} selected={target.Text.Length} correct={ok} {target.Hint}");
        return ok ? 0 : 1;
    }

    private static void Check(bool ok, string name, Target? target = null)
    {
        if (!ok) throw new InvalidOperationException($"FAIL {name}: {target?.App} {target?.Access} {target?.Hint}");
        Console.WriteLine("PASS " + name);
    }
}
