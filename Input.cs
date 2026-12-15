using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal int Width { get { return Right - Left; } }
        internal int Height { get { return Bottom - Top; } }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Point { internal int X, Y; }

    internal delegate bool WindowCallback(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(WindowCallback callback, IntPtr state);
    [DllImport("user32.dll")] internal static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hwnd, StringBuilder buffer, int size);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(Point point);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] internal static extern bool PrintWindow(IntPtr hwnd, IntPtr dc, uint flags);
}

internal sealed class Input
{
    readonly Action checkWindow;
    readonly InputPriority priority;

    internal Input(Action checkWindow, InputPriority priority)
    {
        this.checkWindow=checkWindow;
        this.priority=priority;
    }

    const uint Root = 2;
    const int WheelDelta = 120;
    enum Device : uint { Mouse, Keyboard }
    [Flags] enum Mouse : uint { LeftDown = 2, LeftUp = 4, Wheel = 0x800 }
    [Flags] enum KeyFlags : uint { Down = 0, Extended = 1, Up = 2, Unicode = 4 }
    enum Key : ushort {
        Backspace = 8, Tab = 9, Enter = 13, Shift = 16, Ctrl = 17, Alt = 18, Space = 32,
        PageUp = 33, PageDown, End, Home, Left, Up, Right, Down, Insert = 45, Delete = 46,
        F1 = 112, F2, F3, F4, F5, F6, F7, F8, F9, F10, F11, F12
    }

    // Windows x64 INPUT 对齐到 8 字节，键盘和鼠标共用同一段内存。
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Packet
    {
        [FieldOffset(0)] internal Device Kind;
        [FieldOffset(8)] internal ushort VirtualKey;
        [FieldOffset(10)] internal ushort Scan;
        [FieldOffset(12)] internal KeyFlags Flags;
        [FieldOffset(16)] internal int Wheel;
        [FieldOffset(20)] internal Mouse MouseFlags;
    }

    [DllImport("user32.dll")] static extern uint SendInput(uint count, [In] Packet[] entries, int size);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);

    internal static ushort[] ParseKeys(string chord)
    {
        string[] parts = chord.ToUpperInvariant().Split('+');
        List<ushort> result = new List<ushort>();
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].Trim();
            Key key;
            if (token.Length == 1 && ((token[0] >= 'A' && token[0] <= 'Z') || (token[0] >= '0' && token[0] <= '9')))
                key = (Key)token[0];
            else if (!Enum.TryParse(token, true, out key) || !key.ToString().Equals(token, StringComparison.OrdinalIgnoreCase) || !Enum.IsDefined(typeof(Key), key))
                throw new UserMessage("请使用字母、数字、方向键、功能键或常用编辑键。");
            bool modifier = key == Key.Ctrl || key == Key.Shift || key == Key.Alt;
            if (modifier == (i == parts.Length - 1) || result.Contains((ushort)key))
                throw new UserMessage("请按 Ctrl+A 或 Shift+Tab 的格式指定组合键。");
            result.Add((ushort)key);
        }
        return result.ToArray();
    }

    void Send(Packet[] packets)
    {
        checkWindow();
        if (SendInput((uint)packets.Length, packets, Marshal.SizeOf(typeof(Packet))) != packets.Length)
            throw new UserMessage("系统未完整接收输入，请检查窗口权限和已执行的内容。");
        priority.Sent(null);
    }

    internal void Chord(ushort[] keys)
    {
        Packet[] packets = new Packet[keys.Length * 2];
        for (int i = 0; i < keys.Length; i++)
        {
            ushort key = keys[i];
            KeyFlags flags = key >= (ushort)Key.PageUp && key <= (ushort)Key.Delete ? KeyFlags.Extended : KeyFlags.Down;
            packets[i] = new Packet { Kind = Device.Keyboard, VirtualKey = key, Flags = flags };
            packets[packets.Length - 1 - i] = new Packet { Kind = Device.Keyboard, VirtualKey = key, Flags = flags | KeyFlags.Up };
        }
        Send(packets);
    }

    internal void Type(string text, AutomationElement expected = null)
    {
        AutomationElement focus = expected ?? AutomationElement.FocusedElement;
        if (focus == null || focus.Current.IsPassword)
            throw new UserMessage("请先选中普通输入框。密码请自行输入。");
        const int Chunk = 4;
        int start = 0;
        while (start < text.Length)
        {
            int count = Math.Min(Chunk, text.Length - start);
            if (start + count < text.Length && Char.IsHighSurrogate(text[start + count - 1])) count++;
            Packet[] packets = new Packet[count * 2];
            for (int i = 0; i < count; i++)
            {
                char ch = text[start + i];
                packets[i * 2] = new Packet { Kind = Device.Keyboard, Scan = ch, Flags = KeyFlags.Unicode };
                packets[i * 2 + 1] = new Packet { Kind = Device.Keyboard, Scan = ch, Flags = KeyFlags.Unicode | KeyFlags.Up };
            }
            if (!focus.Current.HasKeyboardFocus)
                priority.Yield("focusChanged");
            Send(packets);
            start += count;
            if (start < text.Length) System.Threading.Thread.Sleep(8);
        }
    }

    internal void Pointer(Step step, Native.Rect area, IntPtr window)
    {
        if (step.X >= area.Width || step.Y >= area.Height)
            throw new UserMessage("坐标超出窗口，请重新查看窗口大小。");
        Native.Point point = new Native.Point { X = area.Left + step.X, Y = area.Top + step.Y };
        ClickAt(point, window, step.Op, step.Ticks);
    }

    internal void ClickAt(Native.Point point, IntPtr window, Operation op, int ticks)
    {
        checkWindow();
        if (Native.GetAncestor(Native.WindowFromPoint(point), Root) != window || !SetCursorPos(point.X, point.Y))
            throw new UserMessage("操作位置被遮挡或超出屏幕，请先调整窗口。");
        priority.Sent(point);
        System.Threading.Thread.Sleep(20);
        checkWindow();
        if (Native.GetAncestor(Native.WindowFromPoint(point), Root) != window)
            throw new UserMessage("指针下方的窗口已经变化，已取消点击。");
        if (op == Operation.scroll)
        {
            Send(new[] { new Packet { MouseFlags = Mouse.Wheel, Wheel = ticks * WheelDelta } });
            return;
        }
        Packet down = new Packet { MouseFlags = Mouse.LeftDown };
        Packet up = new Packet { MouseFlags = Mouse.LeftUp };
        Send(op == Operation.doubleClick ? new[] { down, up, down, up } : new[] { down, up });
    }
}
