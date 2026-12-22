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
    private readonly HashSet<UserAction> registered = [];
    public event Action<UserAction>? Triggered;

    public Hotkeys() => source.AddHook(Proc);

    public bool Register(UserAction action, uint key, uint modifiers = 3)
    {
        if (registered.Contains(action)) Unregister(action);
        if (!PInvoke.RegisterHotKey((HWND)source.Handle, 100 + (int)action, (HOT_KEY_MODIFIERS)(modifiers | 0x4000), key))
            return false;
        registered.Add(action);
        return true;
    }

    public void Unregister(UserAction action)
    {
        if (registered.Remove(action)) PInvoke.UnregisterHotKey((HWND)source.Handle, 100 + (int)action);
    }

    public static bool IsDown(int key) => PInvoke.GetAsyncKeyState(key) < 0;

    private nint Proc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        var action = (UserAction)((int)wParam - 100);
        if (msg == 0x0312 && registered.Contains(action))
        {
            handled = true;
            Triggered?.Invoke(action);
        }
        return 0;
    }

    public void Dispose()
    {
        foreach (var item in registered.ToArray()) Unregister(item);
        source.Dispose();
    }
}
