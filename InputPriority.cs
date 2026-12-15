using System;
using System.Runtime.InteropServices;
using System.Threading;

internal sealed class InputPriority
{
    internal const int IdleMs = 1500, QueueMs = 4000, PollMs = 40;
    enum Button { Left=1, Right=2, Middle=4, X1=5, X2=6, Shift=16, Ctrl=17, Alt=18, LWin=91, RWin=92 }
    static readonly Button[] Buttons=(Button[])Enum.GetValues(typeof(Button));

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { internal uint Size, Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput value);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Native.Point point);

    internal struct Sample
    {
        internal uint Tick;
        internal Native.Point Cursor;
        internal bool Held;
        internal bool Same(Sample other)
        {
            return Tick == other.Tick && Cursor.X == other.Cursor.X && Cursor.Y == other.Cursor.Y;
        }
    }

    static Sample Read()
    {
        LastInput last = new LastInput {Size=(uint)Marshal.SizeOf(typeof(LastInput))};
        Sample current = new Sample();
        if (!GetCursorPos(out current.Cursor) || !GetLastInputInfo(ref last))
            throw new UserMessage("无法确认当前键鼠状态，本次已停止输入。");
        current.Tick = last.Tick;
        foreach (Button button in Buttons)
            if (Native.GetAsyncKeyState((int)button) < 0) { current.Held=true; break; }
        return current;
    }

    internal enum Decision { Ready, Wait, Busy, Interrupted }
    internal static Decision Evaluate(Sample current, Sample? active, Sample? own, uint now, int queued)
    {
        if (active.HasValue)
            return !current.Held && current.Same(active.Value) ? Decision.Ready : Decision.Interrupted;
        int idle = unchecked((int)(now-current.Tick));
        if (!current.Held && (idle>=IdleMs || (own.HasValue && current.Same(own.Value))))
            return Decision.Ready;
        return queued>=QueueMs ? Decision.Busy : Decision.Wait;
    }

    // 同一 MCP 进程串行执行。只保留最近一次输入时间与光标位置，不采集键值。
    static Sample? own;
    Sample? active;
    internal string Reason { get; private set; }
    internal int WaitedMs { get; private set; }

    internal void Begin(Action checkTime, CancellationToken token, Action onBusy)
    {
        bool reported = false;
        int start = Environment.TickCount;
        IntPtr initial = Native.GetForegroundWindow();
        for (;;)
        {
            checkTime();
            Sample current = Read();
            int now = Environment.TickCount;
            WaitedMs = unchecked(now-start);
            if (Native.GetForegroundWindow()!=initial) Yield("foregroundChanged");
            Decision state = Evaluate(current,null,own,unchecked((uint)now),WaitedMs);
            if (state==Decision.Ready) { active=current; return; }
            own=null;
            if (state==Decision.Busy) Yield("userBusy");
            if (!reported) { onBusy(); reported = true; }
            token.WaitHandle.WaitOne(PollMs);
        }
    }

    internal void Check()
    {
        if (active.HasValue && Evaluate(Read(),active,null,0,0)==Decision.Interrupted) Yield("userInput");
    }

    internal void Sent(Native.Point? destination)
    {
        if (!active.HasValue) return;
        Sample current = Read();
        Native.Point expected = destination ?? active.Value.Cursor;
        if (current.Held || expected.X!=current.Cursor.X || expected.Y!=current.Cursor.Y) Yield("userInput");
        active = own = current;
    }

    internal void Yield(string reason)
    {
        Reason=reason;
        own=null;
        throw new UserMessage(reason=="userBusy" ? "键鼠正在使用，本批没有开始。请空闲后重新发起。" :
            "检测到接管或目标切换，已让出键鼠。请核对当前进度后再继续。");
    }
}
