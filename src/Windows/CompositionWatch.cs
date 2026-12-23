using System.Runtime.InteropServices;
using Windows.Win32.System.Com;
using Windows.Win32.UI.Accessibility;
using static Windows.Win32.UI.Accessibility.TextEditChangeType;

namespace InputAssistant.Windows;

public sealed partial class Targets
{
    // The edit notification precedes the corresponding UIA text change. Chromium
    // can end composition with an ordinary text change alone. Do not read the
    // event strings, retain preedit text or subscribe to other controls.
    [ComVisible(true)]
    private sealed class CompositionWatch(IUIAutomation3 client,IUIAutomationElement field,
        Action<FieldChange> changed) : IUIAutomationTextEditTextChangedEventHandler, IDisposable
    {
        private const int Idle=0, Updating=1, Preedit=2;
        private int phase;
        internal bool Active => Volatile.Read(ref phase)!=Idle;

        internal static CompositionWatch? Attach(IUIAutomationElement? field,Action<FieldChange> changed)
        {
            if (field==null || !OperatingSystem.IsWindowsVersionAtLeast(10) ||
                automation is not IUIAutomation3 client) return null;
            var watch=new CompositionWatch(client,field,changed);
            try
            {
                client.AddTextEditTextChangedEventHandler(field,TreeScope.TreeScope_Element,
                    TextEditChangeType_Composition,null,watch);
                client.AddTextEditTextChangedEventHandler(field,TreeScope.TreeScope_Element,
                    TextEditChangeType_CompositionFinalized,null,watch);
                return watch;
            }
            catch (Exception e) when (IsHostError(e)) { watch.Dispose(); return null; }
        }

        unsafe void IUIAutomationTextEditTextChangedEventHandler.HandleTextEditTextChangedEvent(
            IUIAutomationElement sender,TextEditChangeType type,SAFEARRAY* eventStrings)
        {
            bool committed=type==TextEditChangeType_CompositionFinalized;
            Volatile.Write(ref phase,committed ? Idle : Updating);
            changed(committed ? FieldChange.Text : FieldChange.Selection);
        }

        internal void TextChanged()
        {
            if (Interlocked.CompareExchange(ref phase,Preedit,Updating)==Preedit)
                Interlocked.CompareExchange(ref phase,Idle,Preedit);
        }

        public void Dispose()
        {
            if (!OperatingSystem.IsWindowsVersionAtLeast(10)) return;
            try { client.RemoveTextEditTextChangedEventHandler(field,this); }
            catch (Exception e) when (IsHostError(e)) { }
        }
    }
}
