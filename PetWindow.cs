using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

internal sealed class PetWindow : NativeWindow
{
    const int MovingMs = 16, ActionMs = 40, IdleMs = 200, MinActionMs = 560, DoneMs = 1800, NoticeMs = 3200, PreviewMs = 1850;
    const int Wake = 0x8001;
    const int Hide = 0, Popup = unchecked((int)0x80000000);
    const int Layered = 0x80000, Transparent = 0x20, ToolWindow = 0x80, NoActivate = 0x08000000;
    const int NoFocus = 0x10, Show = 0x40, NoSize = 1, Alpha = 2, SourceAlpha = 1;
    static readonly IntPtr Topmost = new IntPtr(-1);
    static readonly object Gate = new object();
    static bool running;
    static IntPtr receiver;
    static PetFrame incoming, ending;
    static readonly string[] PreviewLabels = { "待机", "定位", "点击", "输入", "等待", "待确认", "暂停", "完成", "异常" };
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly bool preview;
    readonly PetMotion motion = new PetMotion();
    readonly Timer timer = new Timer { Interval = MovingMs };
    MemoryMappedViewAccessor owner;
    bool hidden;
    PetFrame visible, finish;
    long since, first;
    bool terminal;
    int side;
    PetArt art;

    [StructLayout(LayoutKind.Sequential)]
    struct Blend { internal byte Op, Flags, Opacity, Format; }
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window,int message,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr window, int command);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int w, int h, int flags);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref Point destination,
        ref Size size, IntPtr source, ref Point offset, int key, ref Blend blend, int flags);
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr bitmap);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr bitmap);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);

    // 快速批次只保留最新动作和最终结果。暂停或异常跳过最短展示时间。
    internal static void Publish(PetFrame frame, bool final = false)
    {
        lock (Gate)
        {
            if (!running && !resident)
            {
                IntPtr shared = Resident;
                if (shared != IntPtr.Zero)
                {
                    if (frame.State != Pose.Idle)
                        PostMessage(shared,Relay,new IntPtr((int)frame.State),new IntPtr(final ? 1 : 0));
                    return;
                }
            }
            if (final) ending = frame;
            else { incoming = frame; ending = null; }
            if (running)
            {
                if (receiver != IntPtr.Zero) PostMessage(receiver,Wake,IntPtr.Zero,IntPtr.Zero);
                return;
            }
            running = true;
            Thread thread = new Thread(delegate() { new PetWindow(false).Run(); });
            thread.IsBackground = true;
            thread.Name = "SwiftDesk.Otter";
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
    }

    internal PetWindow(bool previewMode) { preview = previewMode; }

    internal void Run()
    {
        using (timer)
        using (MemoryMappedFile shared = MemoryMappedFile.CreateOrOpen(@"Local\SwiftDesk.Pet.Owner",sizeof(long)))
        using (owner = shared.CreateViewAccessor())
        using (art = new PetArt())
        {
            CreateHandle(new CreateParams { Caption = "", Style = Popup, ExStyle = Layered | Transparent | ToolWindow | NoActivate });
            if (!preview) lock (Gate) receiver = Handle;
            if (resident) slot.Write(0,Handle.ToInt64());
            ApplyInput();
            LoadLayout();
            timer.Tick += Tick;
            clock.Restart();
            Tick(null,EventArgs.Empty);
            timer.Start();
            Application.Run();
            timer.Stop();
            ShowWindow(Handle,Hide);
            DestroyHandle();
            if (painted != null) painted.Dispose();
        }
    }

    const int Relay = Wake+2, Quit = Wake+3;
    static readonly MemoryMappedFile channel = MemoryMappedFile.CreateOrOpen(@"Local\SwiftDesk.Otter.Resident.v12",sizeof(long));
    static readonly MemoryMappedViewAccessor slot = channel.CreateViewAccessor();
    static bool resident;
    static IntPtr Resident
    {
        get
        {
            IntPtr h = new IntPtr(slot.ReadInt64(0));
            return IsWindow(h) ? h : IntPtr.Zero;
        }
    }

    internal static void Stay(bool stop)
    {
        if (stop)
        {
            IntPtr h = Resident;
            if (h != IntPtr.Zero) PostMessage(h,Quit,IntPtr.Zero,IntPtr.Zero);
            return;
        }
        bool created;
        using (Mutex instance = new Mutex(true,@"Local\SwiftDesk.Otter.Singleton.v12",out created))
        {
            if (!created) return;
            resident = running = true;
            incoming = new PetFrame(Pose.Idle,"待机");
            new PetWindow(false).Run();
            slot.Write(0,0L);
        }
    }

    enum Drag { None, Move, Resize }
    const int SetCursorMessage=0x20, MouseActivate=0x21, NeverActivate=3, LeftDown=0x201, LeftUp=0x202, RightDown=0x204, RightUp=0x205;
    const int SetInput=Wake+1, ExtendedStyle=-20;
    const int MinSize=72, MaxSize=360;
    [DllImport("user32.dll")] static extern int GetWindowLongW(IntPtr window,int slot);
    [DllImport("user32.dll")] static extern int SetWindowLongW(IntPtr window,int slot,int value);
    [DllImport("user32.dll")] static extern IntPtr SendMessageW(IntPtr window,int msg, IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] static extern bool ScreenToClient(IntPtr hwnd,ref Point point);
    static volatile bool pass;
    static readonly string LayoutFile = Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA"),"SwiftDesk","otter-placement.txt");
    Point position, startMouse, startPosition;
    int startSide;
    Drag dragging;
    int heldButton;
    Bitmap painted;

    bool OnHat(int x,int y)
    {
        if (painted == null || x < 0 || y < 0 || x >= painted.Width || y >= painted.Height/2) return false;
        Color color = painted.GetPixel(x,y);
        return color.R > 185 && color.G > 105 && color.R-color.B > 68;
    }

    internal static void Automation(bool enabled)
    {
        pass = enabled;
        IntPtr h;
        lock (Gate) h = receiver;
        if (h == IntPtr.Zero) h = Resident;
        if (h != IntPtr.Zero) SendMessageW(h,SetInput,new IntPtr(enabled ? 1 : 0),IntPtr.Zero);
    }

    void ApplyInput()
    {
        int style = GetWindowLongW(Handle,ExtendedStyle);
        SetWindowLongW(Handle,ExtendedStyle,pass ? style | Transparent : style & ~Transparent);
    }

    void LoadLayout()
    {
        IntPtr target = Native.GetForegroundWindow();
        Rectangle area = Screen.FromHandle(target).WorkingArea;
        uint dpi = GetDpiForWindow(target);
        side = dpi == 0 ? PetArt.Side : (int)Math.Round(PetArt.Side * dpi / 96.0);
        position = new Point(area.Right-side-side/6,area.Bottom-side-side/6);
        if (!File.Exists(LayoutFile)) return;
        string[] values = File.ReadAllText(LayoutFile).Split(',');
        int x,y,size;
        if (values.Length == 3 && Int32.TryParse(values[0],out x) && Int32.TryParse(values[1],out y) &&
            Int32.TryParse(values[2],out size) && size >= MinSize && size <= MaxSize)
        {
            side = size;
            position = new Point(x,y);
            Clamp();
        }
    }

    void Clamp()
    {
        Rectangle bounds = Screen.FromPoint(new Point(position.X+side/2,position.Y+side/2)).WorkingArea;
        position.X = Math.Max(bounds.Left,Math.Min(position.X,bounds.Right-side));
        position.Y = Math.Max(bounds.Top,Math.Min(position.Y,bounds.Bottom-side));
    }

    void DragTo()
    {
        Point cursor = Cursor.Position;
        int dx = cursor.X-startMouse.X, dy = cursor.Y-startMouse.Y;
        if (dragging == Drag.Move)
            position = new Point(startPosition.X+dx,startPosition.Y+dy);
        else
        {
            side = Math.Max(MinSize,Math.Min(MaxSize,startSide+dx));
            int shift = (startSide-side)/2;
            position = new Point(startPosition.X+shift,startPosition.Y+shift);
        }
        Clamp();
    }

    void EndDrag()
    {
        if (dragging == Drag.None) return;
        DragTo();
        dragging = Drag.None;
        if (preview || position == startPosition && side == startSide) return;
        Directory.CreateDirectory(Path.GetDirectoryName(LayoutFile));
        File.WriteAllText(LayoutFile,position.X+","+position.Y+","+side);
    }

    protected override void WndProc(ref Message message)
    {
        switch (message.Msg)
        {
            case SetCursorMessage:
                if (pass) break;
                Point point = Cursor.Position;
                ScreenToClient(Handle,ref point);
                bool sizing = dragging == Drag.Resize || (dragging == Drag.None && OnHat(point.X,point.Y));
                SetCursor(sizing ? Cursors.SizeWE.Handle : Cursors.Hand.Handle);
                message.Result = new IntPtr(1);
                return;
            case Wake: timer.Interval = MovingMs; return;
            case SetInput: pass = message.WParam != IntPtr.Zero; ApplyInput(); return;
            case Relay:
                int state = message.WParam.ToInt32();
                if (state >= 0 && state < PreviewLabels.Length)
                    Publish(new PetFrame((Pose)state,PreviewLabels[state]),message.LParam != IntPtr.Zero);
                return;
            case Quit: Application.ExitThread(); return;
            case MouseActivate: message.Result = new IntPtr(NeverActivate); return;
            case LeftDown:
            case RightDown:
                if (pass || dragging != Drag.None) return;
                startPosition = position;
                startSide = side;
                startMouse = Cursor.Position;
                long packed = message.LParam.ToInt64();
                dragging = message.Msg == RightDown || OnHat((short)packed,(short)(packed >> 16)) ? Drag.Resize : Drag.Move;
                // 非激活浮层离开可见像素会失去捕获。拖动期间只观察发起拖动的按键。
                heldButton = message.Msg == LeftDown ? 1 : 2;
                timer.Interval = MovingMs;
                return;
            case LeftUp: if (heldButton == 1) EndDrag(); return;
            case RightUp: if (heldButton == 2) EndDrag(); return;
        }
        base.WndProc(ref message);
    }

    void Set(PetFrame frame, long now)
    {
        visible = frame;
        since = now;
    }

    void Tick(object sender, EventArgs args)
    {
        long now = clock.ElapsedMilliseconds;
        if (preview)
        {
            int index = (int)(now / PreviewMs);
            if (index >= PreviewLabels.Length) { Application.ExitThread(); return; }
            if (visible == null || (int)visible.State != index)
                Set(new PetFrame((Pose)index,PreviewLabels[index]),now);
        }
        else
        {
            lock (Gate)
            {
                if (incoming != null)
                {
                    if (terminal || visible == null || visible.State == Pose.Idle || visible.State == Pose.Confirm) first = now;
                    terminal = false;
                    Set(incoming,now);
                    incoming = null;
                    finish = null;
                }
                if (ending != null) { finish = ending; ending = null; }
                if (finish != null && (visible == null || finish.State != Pose.Done || now-first >= MinActionMs))
                {
                    terminal = true;
                    Set(finish,now);
                    finish = null;
                }
                if (terminal && now-since >= (visible.State == Pose.Done ? DoneMs : NoticeMs))
                {
                    terminal = false;
                    Set(new PetFrame(Pose.Idle,"待机"),now);
                }
            }
        }
        // 多个 Codex 连接只共享一个窗口编号。最新操作的海獭置顶，其他实例停止绘制。
        IntPtr active = new IntPtr(owner.ReadInt64(0));
        if (now == since && (preview || visible.State != Pose.Idle) || !IsWindow(active))
            owner.Write(0,Handle.ToInt64());
        else if (active != Handle)
        {
            if (!hidden) ShowWindow(Handle,Hide);
            hidden = true;
            timer.Interval = IdleMs;
            return;
        }
        hidden = false;
        motion.Advance(visible.State,now);
        if (dragging != Drag.None)
        {
            if (Native.GetAsyncKeyState(heldButton) < 0) DragTo();
            else EndDrag();
        }
        timer.Interval = dragging != Drag.None || motion.Moving(visible.State) ? MovingMs :
            visible.State == Pose.Idle ? IdleMs : ActionMs;
        Bitmap previous = painted;
        painted = art.Render(side,motion,now);
        Present(painted,position);
        if (previous != null) previous.Dispose();
    }

    void Present(Bitmap frame, Point position)
    {
        IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
        IntPtr pixels = frame.GetHbitmap(Color.FromArgb(0));
        IntPtr old = SelectObject(dc,pixels);
        Point source = Point.Empty;
        Size size = frame.Size;
        Blend blend = new Blend { Opacity = 255, Format = SourceAlpha };
        UpdateLayeredWindow(Handle,IntPtr.Zero,ref position,ref size,dc,ref source,0,ref blend,Alpha);
        SelectObject(dc,old);
        DeleteObject(pixels);
        DeleteDC(dc);
        SetWindowPos(Handle,Topmost,position.X,position.Y,0,0,NoFocus | NoSize | Show);
    }
}
