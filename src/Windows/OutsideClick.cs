using System.Windows.Interop;
using Windows.Win32;
using Windows.Win32.Foundation;
using Windows.Win32.UI.Input;

namespace InputAssistant.Windows;

// An inactive HWND cannot capture clicks in another process. Listen only while
// a transient surface is open. Raw input leaves the destination click intact.
public sealed class OutsideClick : IDisposable
{
    private readonly HwndSource source;
    private readonly nint popup;
    private readonly Action dismiss;
    private bool active;

    public OutsideClick(HwndSource source,Action dismiss,nint popup=0)
    {
        this.source=source;
        this.dismiss=dismiss;
        this.popup=popup;
        active=Register(source.Handle);
        if (active) source.AddHook(Observe);
    }

    private static unsafe bool Register(nint target)
    {
        RAWINPUTDEVICE mouse=new()
        {
            usUsagePage=1,usUsage=2,hwndTarget=(HWND)target,
            dwFlags=target==0 ? RAWINPUTDEVICE_FLAGS.RIDEV_REMOVE : RAWINPUTDEVICE_FLAGS.RIDEV_INPUTSINK
        };
        return PInvoke.RegisterRawInputDevices(&mouse,1,(uint)sizeof(RAWINPUTDEVICE));
    }

    private unsafe nint Observe(nint hwnd,int message,nint w,nint l,ref bool handled)
    {
        const uint down=PInvoke.RI_MOUSE_LEFT_BUTTON_DOWN | PInvoke.RI_MOUSE_RIGHT_BUTTON_DOWN |
            PInvoke.RI_MOUSE_MIDDLE_BUTTON_DOWN | PInvoke.RI_MOUSE_BUTTON_4_DOWN | PInvoke.RI_MOUSE_BUTTON_5_DOWN;
        if (message!=0x00FF) return 0; // WM_INPUT
        RAWINPUT input;
        uint length=(uint)sizeof(RAWINPUT);
        if (PInvoke.GetRawInputData((HRAWINPUT)l,RAW_INPUT_DATA_COMMAND_FLAGS.RID_INPUT,&input,&length,
            (uint)sizeof(RAWINPUTHEADER))!=sizeof(RAWINPUT) || input.header.dwType!=0 ||
            (input.data.mouse.usButtonFlags&down)==0) return 0;
        uint pos=PInvoke.GetMessagePos();
        nint hit=PInvoke.WindowFromPoint(new System.Drawing.Point((short)pos,(short)(pos>>16)));
        if (hit!=hwnd && hit!=popup)
            source.Dispatcher.InvokeAsync(()=> { if (active) dismiss(); });
        return 0;
    }

    public void Dispose()
    {
        if (!active) return;
        active=false;
        Register(0);
        if (!source.IsDisposed) source.RemoveHook(Observe);
    }
}
