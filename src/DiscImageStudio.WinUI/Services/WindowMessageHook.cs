using System;
using System.Runtime.InteropServices;

namespace DiscImageStudio.WinUI.Services;

/// <summary>A window subclass for the messages the WPF window handled through HwndSource hooks
/// (end-of-session queries, minimum/maximum tracking). The handler returns a result to
/// consume a message, or null to pass it on.</summary>
internal sealed class WindowMessageHook : IDisposable
{
    internal delegate IntPtr? Handler(uint message, IntPtr wParam, IntPtr lParam);

    private delegate IntPtr SubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool SetWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id, UIntPtr data);

    [DllImport("comctl32.dll")]
    private static extern bool RemoveWindowSubclass(IntPtr hwnd, SubclassProc proc, UIntPtr id);

    [DllImport("comctl32.dll")]
    private static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);

    private readonly IntPtr _hwnd;
    private readonly UIntPtr _id;
    private readonly SubclassProc _proc;
    private readonly Handler _handler;
    private bool _attached;

    internal WindowMessageHook(IntPtr hwnd, uint id, Handler handler)
    {
        _hwnd = hwnd;
        _id = new UIntPtr(id);
        _handler = handler;
        _proc = OnMessage;
        _attached = hwnd != IntPtr.Zero && SetWindowSubclass(hwnd, _proc, _id, UIntPtr.Zero);
    }

    private IntPtr OnMessage(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data)
        => _handler(message, wParam, lParam) ?? DefSubclassProc(hwnd, message, wParam, lParam);

    public void Dispose()
    {
        if (!_attached) return;
        _attached = false;
        RemoveWindowSubclass(_hwnd, _proc, _id);
    }
}
