using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using InputAssistant.Core;
using InputAssistant.Windows;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task<int> CodeCheck(Func<nint,TextPattern,Task>? workflow=null)
    {
        var executable=Environment.GetEnvironmentVariable("ASSISTANT_CODE_EXE");
        if (executable==null || !File.Exists(executable) || !Path.GetFileName(executable).Equals("Code.exe",StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Set ASSISTANT_CODE_EXE to a VS Code installation.");
        var name="InputAssistant-"+Guid.NewGuid().ToString("N")+".txt";
        string root=Path.GetFullPath("tmp/dev/code-"+Guid.NewGuid().ToString("N"));
        var user=Directory.CreateDirectory(Path.Combine(root,"user","User"));
        File.WriteAllText(Path.Combine(user.FullName,"settings.json"),"""
            {"telemetry.telemetryLevel":"off","update.mode":"none","workbench.startupEditor":"none",
            "editor.accessibilitySupport":"on","window.restoreWindows":"none","files.autoSave":"off",
            "files.hotExit":"onExit","extensions.autoUpdate":false,"workbench.enableExperiments":false}
            """);
        string document=Path.Combine(root,name);
        File.WriteAllText(document,"scope-A code-sample scope-B");
        var start=new ProcessStartInfo(executable){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root};
        foreach (string arg in new[]{"--new-window","--user-data-dir",Path.Combine(root,"user"),"--extensions-dir",Path.Combine(root,"extensions"),
            "--disable-extensions","--disable-telemetry","--disable-updates","--disable-background-networking",
            "--proxy-server=http://127.0.0.1:9","--force-renderer-accessibility",document}) start.ArgumentList.Add(arg);
        using var instance=Process.Start(start)!;
        Console.WriteLine("VS Code "+FileVersionInfo.GetVersionInfo(executable).ProductVersion);
        nint handle=0;
        var label=new StringBuilder(256);
        try
        {
            for (int i=0; i<100; i++)
            {
                await Task.Delay(170);
                instance.Refresh();
                var hwnd=instance.MainWindowHandle;
                if (hwnd==0) continue;
                GetWindowTextW(hwnd,label,label.Capacity);
                if (!label.ToString().Contains(name,StringComparison.Ordinal)) continue;
                handle=hwnd;
                SetForegroundWindow(hwnd);
                break;
            }
            Check(handle!=0,"isolated VS Code document");
            await Task.Delay(2400);
            if (workflow!=null) await ActivateDocument(handle);
            Check(Targets.Foreground==handle,"controlled document active");
            using var targets=new Targets();
            var focus=AutomationElement.FocusedElement;
            if (focus.Current.ClassName.StartsWith("onboarding-",StringComparison.Ordinal) && Targets.Foreground==handle)
            {
                System.Windows.Forms.SendKeys.SendWait("{ESC}");
                await Task.Delay(400);
                if (Targets.Foreground!=handle) return 2;
                focus=AutomationElement.FocusedElement;
            }
            Console.WriteLine($"UIA {focus.Current.ControlType.ProgrammaticName} class={focus.Current.ClassName} enabled={focus.Current.IsEnabled} patterns={string.Join(",",focus.GetSupportedPatterns().Select(p=>p.ProgrammaticName))}");
            var field=await targets.CaptureAsync();
            Console.WriteLine($"Initial editor {field.Access} {field.Hint}");
            if (!field.Writable || field.App!="Code")
            {
                var edits=AutomationElement.FromHandle(handle).FindAll(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ControlTypeProperty,ControlType.Edit)).Cast<AutomationElement>().ToArray();
                foreach (var candidate in edits.Take(6))
                    Console.WriteLine($"Child {candidate.Current.ClassName} focused={candidate.Current.HasKeyboardFocus} enabled={candidate.Current.IsEnabled} {candidate.Current.LocalizedControlType}");
                return 2;
            }
            var element=AutomationElement.FocusedElement;
            if (element==null || !element.TryGetCurrentPattern(TextPattern.Pattern,out var provider)) return 3;
            var text=((TextPattern)provider).DocumentRange;
            var selected=text.FindText("code-sample",false,false);
            if (selected==null) { Console.WriteLine("Editor does not expose the controlled line."); return 4; }
            // A real keyboard selection synchronizes the editor model as well as its accessibility mirror.
            if (Targets.Foreground!=handle) return 3;
            System.Windows.Forms.SendKeys.SendWait("^{HOME}{RIGHT 8}+{RIGHT 11}");
            await Task.Delay(220);
            var verified=await targets.CaptureAsync();
            Check(verified.Text=="code-sample" && verified.App=="Code" && Targets.Foreground==handle,"VS Code selection");
            if (workflow!=null)
            {
                await workflow(handle,(TextPattern)provider);
                return 0;
            }
            var receipt=await targets.CommitAsync(verified,"code-result");
            Console.WriteLine(receipt.State+" "+receipt.Detail+" "+targets.LastMismatch);
            if (!receipt.Success)
            {
                if (Targets.Foreground==handle)
                {
                    var after=AutomationElement.FocusedElement;
                    Console.WriteLine($"After UIA {after.Current.ControlType.ProgrammaticName} class={after.Current.ClassName} focus={after.Current.HasKeyboardFocus}");
                    if (after.Current.ClassName=="native-edit-context" && after.TryGetCurrentPattern(TextPattern.Pattern,out var result))
                    {
                        var doc=((TextPattern)result).DocumentRange.GetText(96);
                        Console.WriteLine($"Controlled line retained={doc.Contains("code-sample")} replaced={doc.Contains("code-result")} left={doc.Contains("scope-A")} right={doc.Contains("scope-B")} length={doc.Length}");
                    }
                }
                return 5;
            }
            var undo=await targets.UndoAsync();
            Check(undo.Success,"VS Code undo");
            return 0;
        }
        finally
        {
            if (!instance.HasExited)
            {
                instance.CloseMainWindow();
                if (!instance.WaitForExit(3500))
                {
                    // Only the process launched here with its own throwaway data directory.
                    instance.Kill(entireProcessTree:true);
                    instance.WaitForExit(3000);
                }
            }
        }
    }

    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(nint h);
}
