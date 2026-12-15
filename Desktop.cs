using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using System.Threading;
using System.Windows.Automation;

internal sealed class Desktop
{
    const int BatchMs = 20000, MaxParents = 96, MaxControls = 800;
    const int Escape = 27;
    const uint RenderFullContent = 2;
    readonly Request request;
    readonly CancellationToken token;
    readonly InputPriority priority = new InputPriority();
    readonly Input input;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly List<object> completed = new List<object>();
    AutomationElement root;
    volatile bool stopped;
    bool refreshed;
    Step pending;

    internal Desktop(Request request, CancellationToken token)
    {
        this.request = request;
        this.token = token;
        input = new Input(CheckInput, priority);
    }

    internal object Execute()
    {
        try
        {
            if (request.Tool == Tool.windows) return Windows();
            if (request.Tool == Tool.inspect) return Inspect();
            using (Mutex mutex = new Mutex(false, @"Local\SwiftDesk.Desktop.Input"))
            {
                bool acquired;
                try { acquired = mutex.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) throw new UserMessage("另一个会话正在操作桌面，请稍后再试。");
                bool pass = request.Target == Workspace.main && Feedback.Enabled;
                try
                {
                    if (pass) PetWindow.Automation(true);
                    return Run();
                }
                finally
                {
                    if (pass) PetWindow.Automation(false);
                    mutex.ReleaseMutex();
                }
            }
        }
        catch (UserMessage error) { return Failure(error.Message); }
        catch (ElementNotAvailableException) { return Failure("界面已刷新，请重新读取窗口。"); }
        catch (ElementNotEnabledException) { return Failure("控件暂不可用，请等待页面加载完成。"); }
        catch (Exception) { return Failure("应用没有响应此操作，请检查当前界面和已完成的步骤。"); }
    }

    object Failure(string message)
    {
        if (stopped || token.IsCancellationRequested) Feedback.Pause("已停止");
        else if (priority.Reason != null)
        {
            switch (priority.Reason)
            {
                case "userBusy": Feedback.Pause("键鼠忙"); break;
                case "userInput": Feedback.Pause("已让出键鼠"); break;
                default: Feedback.Pause("目标已切换"); break;
            }
        }
        return Server.Result(new {
            message, completed, reason=priority.Reason, idleWaitMs=priority.WaitedMs, elapsedMs = clock.ElapsedMilliseconds,
            pending = pending == null ? null : new {step=completed.Count+1,op=pending.Op.ToString()},
            recovery = request.Tool == Tool.run ? "请先检查窗口的实际结果。中断的动作可能已生效，不要重复提交整批操作。" : "请重新读取目标窗口。"
        }, true, null);
    }

    bool Matches(string text)
    {
        return String.IsNullOrEmpty(request.Filter) || (!String.IsNullOrEmpty(text) &&
            text.IndexOf(request.Filter, StringComparison.OrdinalIgnoreCase) >= 0);
    }

    static string WindowTitle(IntPtr handle, StringBuilder buffer)
    {
        int count = Native.GetWindowText(handle, buffer, buffer.Capacity);
        if (count == 0) return String.Empty;
        if (count == buffer.Capacity - 1)
        {
            buffer.EnsureCapacity(Native.GetWindowTextLength(handle) + 1);
            Native.GetWindowText(handle, buffer, buffer.Capacity);
        }
        return buffer.ToString();
    }

    object Windows()
    {
        List<object> windows = new List<object>();
        IntPtr active = Native.GetForegroundWindow();
        StringBuilder title = new StringBuilder(256);
        Native.EnumWindows(delegate(IntPtr handle, IntPtr state) {
            if (!Native.IsWindowVisible(handle)) return true;
            string label = WindowTitle(handle, title);
            if (label.Length == 0 || !Matches(label)) return true;
            uint pid;
            Native.GetWindowThreadProcessId(handle, out pid);
            if (request.Browser.HasValue)
            {
                string expected = request.Browser.Value == Engine.edge ? "msedge" : "chrome";
                try
                {
                    using (Process process = Process.GetProcessById((int)pid))
                        if (!String.Equals(process.ProcessName, expected, StringComparison.OrdinalIgnoreCase)) return true;
                }
                catch (ArgumentException) { return true; }
            }
            if (request.After == Snapshot.controls && windows.Count == 0)
            {
                request.Pid = pid;
                request.Handle = handle;
                request.ExpectedTitle = label;
            }
            windows.Add(new { window = pid + ":" + handle.ToInt64(), title = label,
                foreground = handle == active, minimized = Native.IsIconic(handle) });
            return true;
        }, IntPtr.Zero);
        if (request.After == Snapshot.controls && windows.Count == 1 && !Native.IsIconic(request.Handle))
        {
            request.Filter = request.ControlFilter;
            return Inspect();
        }
        return Server.Result(new { windows, elapsedMs = clock.ElapsedMilliseconds }, false, null);
    }

    Native.Rect Bounds()
    {
        uint pid;
        Native.Rect area;
        IntPtr handle = request.Handle;
        Native.GetWindowThreadProcessId(handle, out pid);
        if (pid != request.Pid || !Native.IsWindowVisible(handle) || !Native.GetWindowRect(handle, out area))
            throw new UserMessage("目标窗口已关闭或变更，请重新选择窗口。");
        if (Native.IsIconic(handle) || area.Width <= 0 || area.Height <= 0)
            throw new UserMessage("请先还原目标窗口。");
        if (request.ExpectedTitle != null)
        {
            StringBuilder title = new StringBuilder(256);
            if (WindowTitle(handle, title) != request.ExpectedTitle) throw new UserMessage("窗口标题已变化，请确认是否切换了标签页。");
        }
        return area;
    }

    void CheckTime()
    {
        if (stopped || token.IsCancellationRequested) throw new UserMessage("已停止本次操作，请检查已完成的步骤。");
        if (clock.ElapsedMilliseconds >= BatchMs) throw new UserMessage("本批操作已超过时间预算，请检查界面并缩短下一批操作。");
    }

    void CheckInput()
    {
        CheckTime();
        Bounds();
        priority.Check();
        if (Native.GetForegroundWindow() != request.Handle) priority.Yield("foregroundChanged");
    }

    void ResolveTitle()
    {
        StringBuilder buffer = new StringBuilder(256);
        bool ambiguous = false;
        Native.EnumWindows(delegate(IntPtr hwnd, IntPtr ignored) {
            if (!Native.IsWindowVisible(hwnd) || WindowTitle(hwnd, buffer) != request.ExpectedTitle) return true;
            if (request.Handle != IntPtr.Zero) { ambiguous = true; return false; }
            request.Handle = hwnd;
            Native.GetWindowThreadProcessId(hwnd, out request.Pid);
            return true;
        }, IntPtr.Zero);
        if (ambiguous) throw new UserMessage("有多个同名窗口，请用窗口编号选择。");
        if (request.Handle == IntPtr.Zero) throw new UserMessage("没有找到完整标题匹配的窗口，请重新查看窗口列表。");
    }

    object Run()
    {
        CheckTime();
        if (request.Handle == IntPtr.Zero) ResolveTitle();
        Bounds();
        using (Timer escape = new Timer(delegate {
            if (Native.GetAsyncKeyState(Escape) < 0) stopped = true;
        }, null, 0, 25))
        {
            bool writing = request.Steps.Exists(s => s.Op != Operation.wait);
            if (request.Target == Workspace.main && writing)
            {
                priority.Begin(CheckTime,token,delegate { Feedback.Show(Pose.Wait,"等待空闲"); });
                Bounds();
                priority.Check();
            }
            if (writing && request.Activate && Native.GetForegroundWindow() != request.Handle)
            {
                if (priority.WaitedMs >= InputPriority.PollMs) priority.Yield("foregroundChanged");
                Native.SetForegroundWindow(request.Handle);
                long deadline = clock.ElapsedMilliseconds + 400;
                while (Native.GetForegroundWindow() != request.Handle && clock.ElapsedMilliseconds < deadline)
                {
                    CheckTime();
                    priority.Check();
                    token.WaitHandle.WaitOne(20);
                }
            }
            foreach (Step step in request.Steps)
            {
                long start = clock.ElapsedMilliseconds;
                CheckInput();
                pending = step;
                Feedback.DesktopStep(step.Op,completed.Count+1,request.Steps.Count);
                Perform(step);
                pending = null;
                completed.Add(new { step = completed.Count + 1, op = step.Op.ToString(), ms = clock.ElapsedMilliseconds - start });
            }
            if (request.After != Snapshot.none)
            {
                CheckInput();
                Feedback.Show(Pose.Locate,"读取结果");
                return Inspect();
            }
        }
        return Server.Result(new { completed, idleWaitMs=priority.WaitedMs, window = request.Pid + ":" + request.Handle.ToInt64(), elapsedMs = clock.ElapsedMilliseconds,
            foreground = Native.GetForegroundWindow() == request.Handle }, false, null);
    }

    void Perform(Step step)
    {
        switch (step.Op)
        {
            case Operation.key: input.Chord(step.Keys); return;
            case Operation.type: input.Type(step.Text); return;
            case Operation.click:
            case Operation.doubleClick:
            case Operation.scroll: input.Pointer(step, Bounds(), request.Handle); return;
        }
        AutomationElement target = Find(step);
        CheckInput();
        if (step.Op == Operation.wait) return;
        object pattern;
        if (step.Op == Operation.fill)
        {
            if (target.Cached.IsPassword) throw new UserMessage("密码请自行输入。");
            if (!target.TryGetCachedPattern(ValuePattern.Pattern, out pattern) || ((ValuePattern)pattern).Cached.IsReadOnly)
                throw new UserMessage("请先选择可编辑的普通输入框。");
        }
        if (step.Op == Operation.focus && target.Current.ControlType != ControlType.Edit)
            throw new UserMessage("真实输入模式只允许点击文本框获取焦点，请明确指定其他控件的动作。");
        System.Windows.Point point;
        if (!target.TryGetClickablePoint(out point))
            throw new UserMessage("目标控件没有可见的点击位置，请先确认窗口未被遮挡。");
        Feedback.Show(Pose.Click,step.Op == Operation.invoke ? "点击" : "点选控件");
        input.ClickAt(new Native.Point {X=(int)point.X,Y=(int)point.Y},request.Handle,Operation.click,0);
        if (step.Op != Operation.fill) return;
        const int FocusBudgetMs = 350;
        long deadline = clock.ElapsedMilliseconds + FocusBudgetMs;
        while (!target.Current.HasKeyboardFocus && clock.ElapsedMilliseconds < deadline)
        {
            CheckInput();
            token.WaitHandle.WaitOne(15);
        }
        CheckInput();
        if (!target.Current.HasKeyboardFocus || target.Current.IsPassword)
            throw new UserMessage("输入框没有获得焦点，已停止填写。");
        Feedback.Show(Pose.Type,"填写");
        input.Chord(Input.ParseKeys("Ctrl+A"));
        if (!target.Current.HasKeyboardFocus) priority.Yield("focusChanged");
        if (step.Text.Length == 0) input.Chord(Input.ParseKeys("Backspace"));
        else input.Type(step.Text, target);
    }

    static string Role(ControlType type)
    {
        string id = type.ProgrammaticName;
        return id.Substring(id.LastIndexOf('.') + 1);
    }

    AutomationElement Find(Step step)
    {
        Condition condition = ControlMemory.Match(step.Name, step.AutomationId);
        if (condition == null)
        {
            List<Condition> filters = new List<Condition> {
                new PropertyCondition(AutomationElement.IsOffscreenProperty, false),
                new PropertyCondition(AutomationElement.IsEnabledProperty, true)
            };
            if (step.Name != null) filters.Add(new PropertyCondition(AutomationElement.NameProperty, step.Name));
            if (step.AutomationId != null) filters.Add(new PropertyCondition(AutomationElement.AutomationIdProperty, step.AutomationId));
            condition = new AndCondition(filters.ToArray());
            ControlMemory.Remember(step.Name, step.AutomationId, condition);
        }
        long deadline = clock.ElapsedMilliseconds + step.Timeout;
        if (root == null) root = AutomationElement.FromHandle(request.Handle);
        CacheRequest cache = new CacheRequest();
        if (step.Role != null) cache.Add(AutomationElement.ControlTypeProperty);
        if (step.Op == Operation.fill)
        {
            cache.Add(AutomationElement.IsPasswordProperty);
            cache.Add(ValuePattern.Pattern);
            cache.Add(ValuePattern.IsReadOnlyProperty);
        }
        using (cache.Activate())
        {
            AutomationElement target = Locate(step, condition);
            if (target != null) return target;
            if (clock.ElapsedMilliseconds < deadline)
            {
                using (ChangeSignal changes = new ChangeSignal())
                {
                    changes.Listen(root);
                    // 首次未命中到订阅完成之间也可能发生变化，先重查再等待。
                    while (true)
                    {
                        CheckInput();
                        target = Locate(step, condition);
                        if (target != null) return target;
                        long left = deadline - clock.ElapsedMilliseconds;
                        if (left <= 0) break;
                        Feedback.Show(Pose.Wait,"等待控件");
                        changes.Wait(token, (int)left);
                    }
                }
            }
        }
        throw new UserMessage("未找到可用控件，请核对名称、编号或等待页面加载。");
    }

    AutomationElement Locate(Step step, Condition condition)
    {
        if (step.Op == Operation.wait && step.Role == null)
            return root.FindFirst(TreeScope.Descendants, condition);
        AutomationElement found = null;
        foreach (AutomationElement item in root.FindAll(TreeScope.Descendants, condition))
        {
            if (step.Role != null && !String.Equals(step.Role, Role(item.Cached.ControlType), StringComparison.OrdinalIgnoreCase)) continue;
            if (step.Op == Operation.wait) return item;
            if (found != null) throw new UserMessage("匹配到多个控件，请同时指定名称、编号或控件类型。");
            found = item;
        }
        return found;
    }

    object Inspect()
    {
        Native.Rect area = Bounds();
        List<object> controls = new List<object>();
        bool truncated = false;
        if (request.After == Snapshot.controls)
        {
            try { truncated = ReadControls(area, controls); }
            catch (ElementNotAvailableException)
            {
                CheckTime();
                area = Bounds();
                root = null;
                controls.Clear();
                refreshed = true;
                truncated = ReadControls(area, controls);
            }
            return ControlMemory.SnapshotFor(request, controls, completed, area, truncated, clock, refreshed);
        }
        string png = request.After == Snapshot.screenshot ? Capture(area) : null;
        return Server.Result(new { completed, window = request.Pid + ":" + request.Handle.ToInt64(), title = request.ExpectedTitle, width = area.Width,
            height = area.Height, foreground = Native.GetForegroundWindow() == request.Handle,
            controls, truncated, elapsedMs = clock.ElapsedMilliseconds }, false, png);
    }

    bool ReadControls(Native.Rect area, List<object> controls)
    {
        CacheRequest cache = new CacheRequest();
        cache.Add(AutomationElement.ControlTypeProperty);
        cache.Add(AutomationElement.NameProperty);
        cache.Add(AutomationElement.AutomationIdProperty);
        cache.Add(AutomationElement.BoundingRectangleProperty);
        cache.Add(AutomationElement.IsOffscreenProperty);
        cache.Add(AutomationElement.IsEnabledProperty);
        cache.Add(AutomationElement.IsPasswordProperty);
        cache.TreeScope = TreeScope.Element | TreeScope.Children;
        cache.TreeFilter = Automation.ControlViewCondition;
        Queue<Tuple<AutomationElement, bool>> queue = new Queue<Tuple<AutomationElement, bool>>();
        queue.Enqueue(Tuple.Create(root ?? AutomationElement.FromHandle(request.Handle), false));
        int parents = 0, visited = 0;
        using (cache.Activate())
        {
            while (queue.Count != 0)
            {
                CheckTime();
                if (++parents > MaxParents) return true;
                Tuple<AutomationElement, bool> parent = queue.Dequeue();
                bool cached = parent.Item2;
                AutomationElementCollection children = cached ? parent.Item1.CachedChildren
                    : parent.Item1.FindAll(TreeScope.Children, Automation.ControlViewCondition);
                if (children == null) continue;
                foreach (AutomationElement child in children)
                {
                    if (++visited > MaxControls) return true;
                    AutomationElement.AutomationElementInformation info = child.Cached;
                    if (info.IsOffscreen || info.IsPassword) continue;
                    if (cached || (child.CachedChildren != null && child.CachedChildren.Count != 0))
                        queue.Enqueue(Tuple.Create(child, !cached));
                    string name = info.Name;
                    string id = info.AutomationId;
                    if (String.IsNullOrEmpty(name) && String.IsNullOrEmpty(id)) continue;
                    if (!Matches(name) && !Matches(id)) continue;
                    System.Windows.Rect rect = info.BoundingRectangle;
                    if (rect.IsEmpty) continue;
                    controls.Add(new { name = name != null && name.Length > 160 ? name.Substring(0, 160) : name,
                        automationId = id, role = Role(info.ControlType), enabled = info.IsEnabled,
                        x = (int)rect.Left - area.Left, y = (int)rect.Top - area.Top,
                        width = (int)rect.Width, height = (int)rect.Height });
                    if (controls.Count >= request.Limit) return true;
                }
            }
        }
        return false;
    }

    string Capture(Native.Rect area)
    {
        using (Bitmap image = new Bitmap(area.Width, area.Height, PixelFormat.Format24bppRgb))
        {
            using (Graphics canvas = Graphics.FromImage(image))
            {
                IntPtr dc = canvas.GetHdc();
                try
                {
                    if (!Native.PrintWindow(request.Handle, dc, RenderFullContent))
                        throw new UserMessage("应用未提供窗口画面，请改用控件读取。");
                }
                finally { canvas.ReleaseHdc(dc); }
            }
            using (MemoryStream bytes = new MemoryStream())
            {
                image.Save(bytes, ImageFormat.Png);
                return Convert.ToBase64String(bytes.GetBuffer(), 0, (int)bytes.Length);
            }
        }
    }
}
