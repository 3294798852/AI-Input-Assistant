using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows.Automation;
using InputAssistant.Core;
using InputAssistant.Windows;
using Forms = System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task<int> NotepadCheck(bool multiline)
    {
        const string source = "甲段。蓝图软件暂定周二交付 v2.1。乙段。";
        string replacement = multiline ? "蓝途软件 v2.1。\r\n计划在周四交付。" : "蓝途软件计划在周四交付 v2.1。";
        const string selection = "蓝图软件暂定周二交付 v2.1。";
        string expected = source.Replace(selection,replacement).ReplaceLineEndings("\n");
        string name = "InputAssistant-"+Guid.NewGuid().ToString("N");
        string directory = Path.GetFullPath("tmp/dev");
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory,name+".txt");
        File.WriteAllText(file,source,Encoding.UTF8);
        var info = new ProcessStartInfo("notepad.exe") { UseShellExecute=false };
        info.ArgumentList.Add(file);
        using var launched = Process.Start(info);
        bool OurFile()
        {
            var label = new StringBuilder(180);
            GetWindowTextW(Targets.Foreground,label,label.Capacity);
            return label.ToString().Contains(name,StringComparison.Ordinal);
        }
        try
        {
            await Until(OurFile);
            using var targets = new Targets();
            var field = AutomationElement.FocusedElement;
            using var host = Process.GetProcessById(field.Current.ProcessId);
            Check(host.ProcessName.Equals("Notepad",StringComparison.OrdinalIgnoreCase) && OurFile(),"isolated Notepad file");
            Console.WriteLine("Class "+field.Current.ClassName+" · "+field.Current.ControlType.ProgrammaticName);
            var pattern = (TextPattern)field.GetCurrentPattern(TextPattern.Pattern);
            string Read() => pattern.DocumentRange.GetText(-1).TrimEnd('\n','\r').ReplaceLineEndings("\n");
            Check(Read()==source && OurFile(),"exact synthetic document");
            pattern.DocumentRange.FindText(selection,false,false)!.Select();
            var target = await targets.CaptureAsync();
            Check(target.Access==Access.Selection && target.Text==selection && OurFile(),"selected span",target);
            var receipt = await targets.CommitAsync(target,replacement);
            Console.WriteLine($"{receipt.State} {receipt.Detail} {targets.LastMismatch} · exact={OurFile() && Read()==expected}");
            if (!receipt.Success || !OurFile() || Read()!=expected) return 2;
            var undo = await targets.UndoAsync();
            Console.WriteLine($"{undo.State} {undo.Detail} {targets.LastMismatch}");
            Check(undo.Success && OurFile() && Read()==source,"Notepad document restored");
            return 0;
        }
        finally
        {
            if (OurFile())
            {
                var node = AutomationElement.FocusedElement;
                if (node.TryGetCurrentPattern(TextPattern.Pattern,out var p))
                {
                    string text = ((TextPattern)p).DocumentRange.GetText(-1).TrimEnd('\n','\r').ReplaceLineEndings("\n");
                    if (OurFile() && (text==source || text==expected))
                    {
                        Forms.SendKeys.SendWait("^s");
                        await Task.Delay(250);
                        if (OurFile()) Forms.SendKeys.SendWait("^w");
                        await Task.Delay(300);
                    }
                }
            }
            if (!OurFile() && File.Exists(file) && File.ReadAllText(file)==source) File.Delete(file);
        }
    }
}
