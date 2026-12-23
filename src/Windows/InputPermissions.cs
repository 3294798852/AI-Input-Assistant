using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using Windows.Win32.UI.Accessibility;

namespace InputAssistant.Windows;

public sealed partial class Targets
{
    [ThreadStatic] private static IUIAutomation? automation;
    private static IUIAutomation AutomationClient => automation ??= (IUIAutomation)new CUIAutomation8();

    private bool Composing(nint handle,string? identity=null,System.Windows.Automation.AutomationElement? field=null,
        Probe? probe=null)
    {
        nint context = ImmGetContext(handle);
        if (context != 0)
        {
            try { if (ImmGetCompositionStringW(context, 8, 0, 0) > 0) return true; }
            finally { ImmReleaseContext(handle, context); }
        }
        if (field==null || !OperatingSystem.IsWindowsVersionAtLeast(10)) return false;
        // Chromium can keep returning the previous composition after it was committed
        // or cancelled. While attached, use this editor's actual edit notifications.
        if (subscription is { Ime: { } watch } current && current.Identity==identity)
            return watch.Active;
        var element = AutomationClient.GetFocusedElement();
        if (element == null) return true;
        if (probe!=null) probe.Element=element;
        object edit = element.GetCurrentPattern(UIA_PATTERN_ID.UIA_TextEditPatternId);
        if (edit is not IUIAutomationTextEditPattern pattern) return false;
        if (probe!=null) probe.WatchComposition=field.Current.FrameworkId=="Chrome";
        return pattern.GetActiveComposition()!=null;
    }

    private static bool SingleLine(Snapshot target)
    {
        if (target.DirectWrite) return (GetWindowLongPtrW(target.Focus,-16)&4)==0;
        // UIA reports web inputs and textareas as Edit. Query the explicit capability
        // only for a multiline write, before changing a short name into a selection.
        var element=automation?.GetFocusedElement();
        if (element==null) return false;
        var properties=element.CurrentAriaProperties;
        try
        {
            return properties.ToString().Split(';').Contains("multiline=false",StringComparer.OrdinalIgnoreCase);
        }
        finally { Marshal.FreeBSTR(properties); }
    }

    private static bool OrdinaryUserProcess(uint pid)
    {
        using var process = OpenProcess(0x1000, false, pid); // PROCESS_QUERY_LIMITED_INFORMATION
        if (process.IsInvalid || !OpenProcessToken(process, 8, out var token)) return false;
        using (token)
            return GetTokenInformation(token, 20, out int elevated, sizeof(int), out _) && elevated == 0;
    }

    [DllImport("kernel32.dll")] private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, uint id);
    [DllImport("advapi32.dll")] private static extern bool OpenProcessToken(SafeProcessHandle process,
        uint access, out SafeAccessTokenHandle token);
    [DllImport("advapi32.dll")] private static extern bool GetTokenInformation(SafeAccessTokenHandle token,
        int kind, out int data, int size, out int actual);
    [DllImport("imm32.dll")] private static extern nint ImmGetContext(nint handle);
    [DllImport("imm32.dll")] private static extern bool ImmReleaseContext(nint handle, nint context);
    [DllImport("imm32.dll")] private static extern int ImmGetCompositionStringW(nint context, int index, nint buffer, int length);
}
