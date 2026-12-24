using System.Windows.Interop;
using InputAssistant.Core;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input.KeyboardAndMouse;

namespace InputAssistant.Windows;

public sealed class Hotkeys : IDisposable
{
    private readonly HwndSource source = new(new HwndSourceParameters("InputAssistant.Hotkeys")
    {
        ParentWindow = (nint)(-3), Width = 0, Height = 0, WindowStyle = 0
    });
    private readonly Dictionary<int,(UserAction Action,int Slot,uint Key,uint Modifiers)> registered = [];
    public event Action<UserAction,int>? Triggered;

    public Hotkeys() => source.AddHook(Proc);

    private static int Id(UserAction action,int slot) => 100+16*(int)action+slot;

    public bool Register(UserAction action, uint key, uint modifiers = 3,int slot=0)
    {
        int id=Id(action,slot);
        if (registered.TryGetValue(id,out var old) && old.Key==key && old.Modifiers==modifiers) return true;
        Unregister(action,slot);
        if (!PInvoke.RegisterHotKey((HWND)source.Handle,id,(HOT_KEY_MODIFIERS)(modifiers | 0x4000),key))
            return false;
        registered.Add(id,(action,slot,key,modifiers));
        return true;
    }

    public void Unregister(UserAction action,int slot=0)
    {
        int id=Id(action,slot);
        if (registered.Remove(id)) PInvoke.UnregisterHotKey((HWND)source.Handle,id);
    }

    public bool Available(uint key)
    {
        if (registered.Values.Any(binding=>binding.Modifiers==3 && binding.Key==key)) return true;
        if (!PInvoke.RegisterHotKey((HWND)source.Handle,1,(HOT_KEY_MODIFIERS)3,key)) return false;
        PInvoke.UnregisterHotKey((HWND)source.Handle,1);
        return true;
    }

    public char? AssignedLetter(UserAction action) =>
        registered.TryGetValue(Id(action,0),out var slot) && slot.Modifiers==3 && slot.Key is >= 'A' and <= 'Z'
            ? (char)slot.Key : null;

    public static bool IsDown(int key) => PInvoke.GetAsyncKeyState(key) < 0;

    private nint Proc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == 0x0312 && registered.TryGetValue((int)wParam,out var binding) &&
            (uint)(lParam>>16)==binding.Key && ((uint)lParam&15)==binding.Modifiers)
        {
            handled = true;
            // RegisterHotKey consumes the digit. Keep the host from interpreting the
            // remaining Alt press as a menu command when the user releases it.
            if (binding.Action==UserAction.AcceptSnippet && binding.Modifiers==1 && IsDown(0x12)) Targets.SuppressAltMenu();
            Triggered?.Invoke(binding.Action,binding.Slot);
        }
        return 0;
    }

    public void Dispose()
    {
        foreach (int id in registered.Keys) PInvoke.UnregisterHotKey((HWND)source.Handle,id);
        source.Dispose();
    }
}
