using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using InputAssistant.Core;
using InputAssistant.Desktop;
using InputAssistant.Windows;
using Forms=System.Windows.Forms;

namespace InputAssistant.HostChecks;

internal static partial class Program
{
    private static async Task ActivateDocument(nint window)
    {
        if (Targets.Foreground==window) return;
        using var owner=new Forms.Form { Text="InputAssistant 临时语义测试",Width=450,Height=110,TopMost=true,
            StartPosition=Forms.FormStartPosition.CenterScreen };
        owner.Controls.Add(new Forms.TextBox { Text="单击此处，验证临时文档输入",Dock=Forms.DockStyle.Fill });
        owner.Show();
        owner.Activate();
        await Until(()=>Targets.Foreground==owner.Handle,()=>"activate the dedicated document test prompt");
        Check(SetForegroundWindow(window),"activate only the controlled document");
        await Task.Delay(200);
    }

    private static async Task ExerciseEditor(App app,Services services,Controlled server,SyntheticInput input,
        string start,string end,Func<string> read,Func<nint,bool> owns)
    {
        string scope=server.Example.Source,source=start+scope+end;
        string expected=start+server.Example.Output+end;
        var speech=server.Speech(Protocol.CustomSpeech);
        var prefs=services.Options;
        await services.Settings.Save(prefs,prefs.SaveModel(speech.Model,speech.Connection));
        await services.Book.Save(new Entry(Guid.NewGuid(),MemoryKind.Snippet,new(ScopeKind.Global,""),"通过")
            {Value="同意推进。"});
        var ui=app.Controller;
        ui.TestHost=owns;
        ui.Refresh();
        await BarReady(app,"快捷输入");
        Check(ui.Location?.Access==Access.Selection,"toolbar tracks editor selection");
        string Caption()
        {
            if (!owns(Targets.Foreground)) return "";
            var caption=new StringBuilder(256);
            GetWindowTextW(Targets.Foreground,caption,caption.Capacity);
            return caption.ToString();
        }
        string before=Caption();
        using var events=new FieldEvents();
        var changes=FieldChange.None;
        events.Changed+=change=>changes|=change;
        await KeyboardEdit(app,server.Example.Instruction);
        await Until(()=>!ui.Busy,()=>Describe(app));
        await Task.Delay(180);
        string after=Caption();
        Check(read()==expected && owns(Targets.Foreground),"E in-place selection "+Describe(app)+
            $" events={changes} titleChanged={before!=after} dirtyPrefixOnly={after.TrimStart('*','●','•',' ')==before}");
        var undo=app.Windows.OfType<Notice>().FirstOrDefault();
        Check(undo!=null,"undo offered beside the original edit");
        Click(BarAction(undo!,"撤回"));
        await Until(()=>!ui.Busy);
        Check(read()==source,"E undo "+Describe(app));
        await Say(app,input);
        await Until(()=>!ui.Busy,()=>Describe(app));
        Check(read()==start+scope+Controlled.Phrase+end,"D in-place insert "+Describe(app));
        await app.Last(true);
        Check(read()==source,"D undo "+Describe(app));
        Check(owns(Targets.Foreground),"owned caret before synthetic typing");
        Forms.SendKeys.SendWait("通过");
        await BarReady(app,"常用语候选");
        await app.OnAction(UserAction.AcceptSnippet);
        Check(read()==start+scope+"同意推进。"+end,"S replaces suffix "+Describe(app));
        await app.Last(true);
        Check(read()==start+scope+"通过"+end,"S undo "+Describe(app));
    }

    private static async Task DocumentWorkflow(App app,Services services,Controlled server,SyntheticInput input,bool word,bool translate)
    {
        string name="InputAssistant-"+Guid.NewGuid().ToString("N");
        const string start="甲段。",end="乙段。";
        string scope=server.Example.Source,source=start+scope+end;
        string? file=null;
        dynamic? office=null,document=null;
        nint window=0,body=0;
        TextPattern? text=null;
        bool Owns(nint top)
        {
            if (word) return window!=0 && top!=0 && (top==window || top==body) && document!=null &&
                (int)document!.Windows[1].Hwnd==(int)window;
            var caption=new StringBuilder(220);
            GetWindowTextW(top,caption,caption.Capacity);
            return caption.ToString().Contains(name,StringComparison.Ordinal);
        }
        string Read() => (word ? (string)document!.Content.Text : text!.DocumentRange.GetText(-1)).TrimEnd('\r','\n');
        try
        {
            if (word)
            {
                var type=Type.GetTypeFromProgID("Word.Application") ?? throw new InvalidOperationException("Word required");
                office=Activator.CreateInstance(type)!;
                document=office.Documents.Add();
                document.Content.Text=source;
                document.ActiveWindow.Caption=name;
                office.Visible=true;
                office.Activate();
                window=(nint)(int)document.ActiveWindow.Hwnd;
                Console.WriteLine($"Word {office.Version} {office.Build} new disposable document");
            }
            else
            {
                string folder=Path.GetFullPath("tmp/dev");
                Directory.CreateDirectory(folder);
                file=Path.Combine(folder,name+".txt");
                File.WriteAllText(file,source,Encoding.UTF8);
                var info=new ProcessStartInfo("notepad.exe"){ UseShellExecute=false };
                info.ArgumentList.Add(file);
                using var launched=Process.Start(info);
                await Until(()=> { window=Targets.Foreground; return Owns(window); });
            }
            Check(Owns(window),"unique test document");
            if (Targets.Foreground!=window && !SetForegroundWindow(window))
            {
                var top=AutomationElement.FromHandle(window);
                if (Owns(window) && top.Current.IsEnabled) top.SetFocus();
            }
            await Task.Delay(250);
            if (word)
            {
                var root=AutomationElement.FromHandle(window);
                var editor=root.FindFirst(TreeScope.Descendants,
                    new PropertyCondition(AutomationElement.ClassNameProperty,"_WwG"));
                document!.Range(start.Length,start.Length+scope.Length).Select();
                await ActivateDocument(window);
                body=editor?.Current.NativeWindowHandle ?? 0;
                if (editor!=null && editor.Current.IsKeyboardFocusable && !editor.Current.HasKeyboardFocus) editor.SetFocus();
                await Task.Delay(180);
            }
            await Until(()=>Owns(Targets.Foreground),()=>$"controlled document lost foreground "+
                $"foreground={Targets.Foreground:X} expected={window:X}/{body:X} active app={Process.GetProcessById((int)Targets.Focused().pid).ProcessName}");
            var field=AutomationElement.FocusedElement;
            using var host=Process.GetProcessById(field.Current.ProcessId);
            Console.WriteLine($"Foreground {host.ProcessName} {field.Current.ClassName} {field.Current.ControlType.ProgrammaticName} "+
                $"active={Targets.Foreground:X} expected={window:X}");
            Check(Owns(Targets.Foreground) && host.ProcessName.Equals(word ? "WINWORD":"Notepad",
                StringComparison.OrdinalIgnoreCase),"owned foreground editor");
            if (!word) text=(TextPattern)field.GetCurrentPattern(TextPattern.Pattern);
            Check(Read()==source,"exact initial contents");
            if (word) document!.Range(start.Length,start.Length+scope.Length).Select();
            else text!.DocumentRange.FindText(scope,false,false)!.Select();
            if (translate)
            {
                app.Controller.TestHost=Owns;
                app.Controller.Refresh();
                await TranslateSelection(app,services,server);
                Check(Owns(Targets.Foreground) && Read()==start+server.Example.Output+end,"only the selected text translated");
                await app.Last(true);
                Check(Read()==source,"undo restores the document");
            }
            else await ExerciseEditor(app,services,server,input,start,end,Read,Owns);
        }
        finally
        {
            app.Controller.TestHost=null;
            app.Controller.Cancel();
            if (document!=null)
            {
                document.Close(0);
                Marshal.FinalReleaseComObject((object)document);
            }
            if (office!=null)
            {
                if (office.Documents.Count==0) office.Quit(0);
                Marshal.FinalReleaseComObject((object)office);
            }
            if (file!=null && window!=0 && Owns(Targets.Foreground) && text!=null)
            {
                string actual=Read();
                if (actual==start+scope+"通过"+end && Owns(Targets.Foreground))
                {
                    text.DocumentRange.Select();
                    await Task.Delay(80);
                    var current=AutomationElement.FocusedElement;
                    if (Owns(Targets.Foreground) && current.TryGetCurrentPattern(ValuePattern.Pattern,out var value))
                        ((ValuePattern)value).SetValue(source);
                    else if (Owns(Targets.Foreground))
                    {
                        using var reset=new Targets();
                        var original=await reset.CaptureAsync();
                        if (original.Text==actual && Owns(Targets.Foreground)) await reset.CommitAsync(original,source);
                    }
                }
                if (Owns(Targets.Foreground) && Read()==source)
                {
                    Forms.SendKeys.SendWait("^s");
                    await Task.Delay(200);
                    if (Owns(Targets.Foreground)) Forms.SendKeys.SendWait("^w");
                    await Task.Delay(300);
                }
            }
            if (file!=null && !Owns(Targets.Foreground) && File.Exists(file) && File.ReadAllText(file)==source) File.Delete(file);
        }
    }
}
