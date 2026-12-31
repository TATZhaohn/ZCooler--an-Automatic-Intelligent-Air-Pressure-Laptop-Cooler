using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace ZCooler;

internal sealed class HotKeys : IDisposable
{
    private readonly HwndSource source;
    private readonly Action<int> execute;
    private const int First = 0x5A30;
    private readonly bool[] active = new bool[3];

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hwnd, int id);

    public HotKeys(Window window, Action<int> execute)
    {
        this.execute = execute;
        source = HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)
            ?? throw new InvalidOperationException("窗口尚未初始化");
        source.AddHook(OnMessage);
    }

    private IntPtr OnMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0312)
        {
            int index = wParam.ToInt32() - First;
            if (index is >= 0 and < 3 && active[index])
            {
                handled = true;
                source.Dispatcher.InvokeAsync(() => execute(index));
            }
        }
        return IntPtr.Zero;
    }

    private void Clear()
    {
        for (int i = 0; i < active.Length; i++)
        {
            if (active[i] && !source.IsDisposed) UnregisterHotKey(source.Handle, First + i);
            active[i] = false;
        }
    }

    public void Set(string[] keys)
    {
        Clear();
        try
        {
            var converter = new KeyGestureConverter();
            for (int i = 0; i < 3; i++)
            {
                var text = keys[i].Trim();
                if (text.Length == 0) continue;
                if (converter.ConvertFromInvariantString(text) is not KeyGesture gesture || gesture.Key == Key.None)
                    throw new FormatException("无效快捷键：" + text);
                // WPF ModifierKeys 的四个标志值与 MOD_* 对应；加 MOD_NOREPEAT 防止长按连切。
                var vk = KeyInterop.VirtualKeyFromKey(gesture.Key);
                if (vk == 0 || !RegisterHotKey(source.Handle, First + i, (uint)gesture.Modifiers | 0x4000, (uint)vk))
                    throw new InvalidOperationException($"快捷键 {text} 不可用：" + new Win32Exception(Marshal.GetLastWin32Error()).Message);
                active[i] = true;
            }
        }
        catch { Clear(); throw; }
    }

    public void Dispose()
    {
        Clear();
        if (!source.IsDisposed) source.RemoveHook(OnMessage);
    }
}
