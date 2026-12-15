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
                try { return Run(); }
                finally { mutex.ReleaseMutex(); }
            }
        }
        catch (UserMessage error) { return Failure(error.Message); }
        catch (ElementNotAvailableException) { return Failure("界面已刷新，请重新读取窗口。"); }
        catch (ElementNotEnabledException) { return Failure("控件暂不可用，请等待页面加载完成。"); }
        catch (Exception) { return Failure("应用没有响应此操作，请检查当前界面和已完成的步骤。"); }
    }

    object Failure(string message)
    {
        return Server.Result(new {
            message, completed, elapsedMs = clock.ElapsedMilliseconds,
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
        if (Native.GetForegroundWindow() != request.Handle)
            throw new UserMessage("目标窗口不在前台，已暂停输入。请检查是否出现了新窗口。");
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
            if (request.Activate && Native.GetForegroundWindow() != request.Handle)
            {
                Native.SetForegroundWindow(request.Handle);
                while (Native.GetForegroundWindow() != request.Handle && clock.ElapsedMilliseconds < 400)
                {
                    CheckTime();
                    token.WaitHandle.WaitOne(20);
                }
            }
            foreach (Step step in request.Steps)
            {
                long start = clock.ElapsedMilliseconds;
                CheckInput();
                pending = step;
                Perform(step);
                pending = null;
                completed.Add(new { step = completed.Count + 1, op = step.Op.ToString(), ms = clock.ElapsedMilliseconds - start });
            }
            if (request.After != Snapshot.none)
            {
                CheckInput();
                return Inspect();
            }
        }
        return Server.Result(new { completed, window = request.Pid + ":" + request.Handle.ToInt64(), elapsedMs = clock.ElapsedMilliseconds,
            foreground = Native.GetForegroundWindow() == request.Handle }, false, null);
    }

    void Perform(Step step)
    {
        switch (step.Op)
        {
            case Operation.key: Input.Chord(step.Keys); return;
            case Operation.type: Input.Type(step.Text, CheckInput); return;
            case Operation.click:
            case Operation.doubleClick:
            case Operation.scroll: Input.Pointer(step, Bounds(), request.Handle, CheckInput); return;
        }
        AutomationElement target = Find(step);
        CheckInput();
        object pattern;
        switch (step.Op)
        {
            case Operation.wait: return;
            case Operation.focus: target.SetFocus(); return;
            case Operation.invoke:
                if (!target.TryGetCachedPattern(InvokePattern.Pattern, out pattern))
                    throw new UserMessage("此控件不支持直接触发，请查看位置后使用点击。");
                CheckInput();
                ((InvokePattern)pattern).Invoke();
                return;
            case Operation.fill:
                if (target.Cached.IsPassword) throw new UserMessage("密码请自行输入。");
                if (!target.TryGetCachedPattern(ValuePattern.Pattern, out pattern) || ((ValuePattern)pattern).Cached.IsReadOnly)
                    throw new UserMessage("此控件无法直接填写，请确认输入框处于可编辑状态。");
                CheckInput();
                ((ValuePattern)pattern).SetValue(step.Text);
                return;
        }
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
        if (step.Op == Operation.invoke) cache.Add(InvokePattern.Pattern);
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
