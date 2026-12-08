using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using BatteryBuddy.Pet.Ui;

namespace BatteryBuddy.App;

/// <summary>
/// The channel shortcuts, registered with Windows on the pet window: Windows tells us only when one of them is
/// pressed, so no other key is ever seen. The hotkey id is the channel number.
/// </summary>
sealed class HotkeyRegistrar : IDisposable
{
    const int WM_HOTKEY = 0x0312;
    const uint MOD_NOREPEAT = 0x4000;   // holding the keys down switches once

    readonly IntPtr _hwnd;
    readonly HwndSource _source;
    readonly HashSet<int> _registered = new();

    public HotkeyRegistrar(Window window)
    {
        _hwnd = new WindowInteropHelper(window).EnsureHandle();
        _source = HwndSource.FromHwnd(_hwnd);
        _source.AddHook(WndProc);
    }

    /// <summary>A shortcut was pressed: the channel it's for.</summary>
    public event Action<int>? Pressed;

    /// <summary>Replaces every registration with these; returns the channels whose keys another app already owns.</summary>
    public IReadOnlyList<int> Register(IEnumerable<Hotkey> hotkeys)
    {
        UnregisterAll();
        var failed = new List<int>();
        foreach (var hotkey in hotkeys)
        {
            if (RegisterHotKey(_hwnd, hotkey.Channel, (uint)hotkey.Modifiers | MOD_NOREPEAT, (uint)hotkey.Key))
                _registered.Add(hotkey.Channel);
            else
            {
                Log.Write($"hotkey {hotkey.Text} for channel {hotkey.Channel}: registration failed ({Marshal.GetLastWin32Error()})");
                failed.Add(hotkey.Channel);
            }
        }
        return failed;
    }

    public void UnregisterAll()
    {
        foreach (int id in _registered) UnregisterHotKey(_hwnd, id);
        _registered.Clear();
    }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY && _registered.Contains(wParam.ToInt32()))
        {
            handled = true;
            Pressed?.Invoke(wParam.ToInt32());
        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        UnregisterAll();
        _source.RemoveHook(WndProc);
    }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(IntPtr hWnd, int id);
}
