using System;
using System.Collections.Generic;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal enum Workspace { main, child }
internal enum Tool { windows, inspect, run, web, status, flow, metrics }
internal enum WebCommand { open, pages, batch, close, reuse, release }
internal enum WebOperation { inspect, read, wait, click, fill, select, memory, tour }
internal enum Engine { chrome, edge }
internal enum Snapshot { none, controls, screenshot }
internal enum Operation { wait, focus, invoke, fill, click, doubleClick, scroll, type, key }

internal sealed class Request
{
    internal Tool Tool;
    internal Workspace Target = Workspace.main;
    internal string ControlFilter, Since;
    internal Map Payload;
    internal Map Web;
    internal string Route;
    internal uint Pid;
    internal IntPtr Handle;
    internal string Filter;
    internal Engine? Browser;
    internal string ExpectedTitle;
    internal int Limit;
    internal Snapshot After;
    internal bool Activate;
    internal readonly List<Step> Steps = new List<Step>();
}

internal sealed class Step
{
    internal Operation Op;
    internal string Name, AutomationId, Role, Text;
    internal int X, Y, Ticks, Timeout;
    internal ushort[] Keys;
}

internal static class Contract
{
    const int MaxSteps = 24, MaxText = 2048, MaxWait = 10000, MaxLimit = 100, DefaultLimit = 40;
    static readonly object DesktopTarget = new { type="string", @enum=Enum.GetNames(typeof(Workspace)), description="main (default) or child. Only when explicitly requested by the user use child on every windows, inspect and run call. A missing child never falls back to main." };
    static readonly object Window = new { type = "string", description = "Exact pid:hwnd returned by windows. Use only the requested app." };
    static readonly object Label = new { type = "string" };
    static readonly object Position = new { type = "integer", minimum = 0 };
    static readonly object StepFields = new {
        op = new { type = "string", @enum = Enum.GetNames(typeof(Operation)) },
        name = Label, automationId = Label, role = Label, x = Position, y = Position,
        ticks = new { type = "integer", minimum = -10, maximum = 10, description = "Scroll wheel notches, positive up." },
        text = new { type = "string", maxLength = MaxText },
        key = new { type = "string", description = "Single key or chord, e.g. Ctrl+A, Tab, Shift+Tab, Enter, Down, F5." },
        timeoutMs = new { type = "integer", minimum = 0, maximum = MaxWait }
    };

    static object Definition(Tool name, string description, object properties, params string[] required)
    {
        return new {
            name = name.ToString(), description,
            annotations = new { readOnlyHint = name == Tool.windows || name == Tool.inspect || name == Tool.status || name == Tool.metrics,
                destructiveHint = name == Tool.run || name == Tool.web || name == Tool.flow },
            inputSchema = new { type = "object", properties, required, additionalProperties = false }
        };
    }

    static readonly object WebSteps = new { type = "array", minItems = 1, maxItems = MaxSteps, items = new {
                    type = "object", additionalProperties = false, required = new[] { "op" },
                    properties = new {
                        op = new { type = "string", @enum = Enum.GetNames(typeof(WebOperation)) },
                        selector = Label, verify = Label, memory = new { type = "boolean" },
                        items = new { type = "array", minItems = 1, maxItems = MaxSteps, items = Label },
                        text = new { type = "string", maxLength = MaxText },
                        timeoutMs = new { type = "integer", minimum = 0, maximum = MaxWait }
                    }
                } };
    static readonly object NativeSteps = new { type = "array", minItems = 1, maxItems = MaxSteps,
        items = new { type = "object", properties = StepFields, required = new[] { "op" }, additionalProperties = false } };

    internal static readonly object[] Tools = {
        Definition(Tool.flow, "One authorized batch on main. Give exactly one target: expectedTitle for desktop steps or origin for DOM steps. Use expectedTitle for real input. For isolated web use origin and page from open. Never opens apps or switches targets. Same step formats as run and web. Returns route and completed steps.",
            new {expectedTitle=Label, activate=new {type="boolean"}, after=new {type="string", @enum=Enum.GetNames(typeof(Snapshot))},
                origin=Label, page=Label, browser=new {type="string", @enum=Enum.GetNames(typeof(Engine))},
                steps=new {anyOf=new object[]{NativeSteps,WebSteps}}}, "steps"),
        Definition(Tool.metrics, "Read local MCP counters and selector cache hits since first call, last 128 execution latencies and MCP process memory and normalized CPU. No desktop or browser access.", new Map()),
        Definition(Tool.status, "SwiftDesk version, independent Windows child session state (child.session and child.ready), isolated browser state and currently shared tabs (page IDs and origins). Does not launch or enumerate browsers.", new Map()),
        Definition(Tool.windows, "List visible windows. With a nonblank title filter, inspect=true reads controls for one unique restored match in the same call. controlFilter matches control names or IDs. Multiple, minimized or missing matches return windows only. To reuse a browser without an extension pass browser and optionally a title substring. Use inspect/run on its existing visible tab with expectedTitle.",
            new { desktop = DesktopTarget, filter = Label, inspect = new { type="boolean" }, controlFilter = Label, limit = new { type="integer", minimum=1, maximum=MaxLimit }, browser = new { type = "string", @enum = Enum.GetNames(typeof(Engine)) } }),
        Definition(Tool.inspect, "Read visible UI Automation controls and window-relative pixel bounds. Filter by name or automation ID substring. Pass since=revision from the last controls result to get delta=true, changed (index and control) and count. Replace those zero-based slots and trim to count. Otherwise replace with full controls. screenshot=true returns the window PNG instead of the controls. Use only when needed. No input.",
            new { desktop = DesktopTarget, window = Window, expectedTitle = Label, since = Label, filter = Label, limit = new { type = "integer", minimum = 1, maximum = MaxLimit },
                screenshot = new { type = "boolean" } }, "window"),
        Definition(Tool.run, "Use real foreground mouse and keyboard input. Stop on user takeover without replaying the batch. Supply window or omit it and give expectedTitle alone for one unique exact match. For known controls combine fill, invoke, wait and after=controls in one call. Keep activate=false unless switching windows is requested. wait/focus/invoke/fill require exact name or automationId and optional role. focus clicks a text field. wait checks visible enabled control (default 2500ms); timeoutMs also works on other control operations. fill replaces value using text. click/doubleClick/scroll require window-relative x,y; scroll also needs ticks. type sends Unicode text to focused field; key takes a chord. Never enter secrets. Stop on error or foreground change. Inspect before retrying; completed actions persist. Use wait at the end to verify expected UI.",
            new { desktop = DesktopTarget, window = Window, expectedTitle = new { type = "string", description = "Exact title from windows. Stop if it changes." }, activate = new { type = "boolean" },
                after = new { type = "string", @enum = Enum.GetNames(typeof(Snapshot)), description = "Optional final observation of the same foreground window, default none. Use a wait step first for asynchronous results." },
                steps = NativeSteps },
            "steps"),
        Definition(Tool.web, "DOM mode. Use run on the foreground browser for real mouse and keyboard input. Reuse an authorized Chrome/Edge tab with command=reuse, exact origin and steps. Optional browser disambiguates. status lists shared tabs. batch takes page and origin from status or pages. release takes shared page and origin and pauses automatic sharing until the user clicks the extension. The tab stays open. open(url) explicitly launches an isolated browser, pages and close refer to that isolated browser only. Steps: inspect, then unique CSS selectors for read, wait (optional contained text), click, fill or select by value. Prefer one shared-tab tour for multiple visible same-origin menu links: selector matches menu buttons, text is exact menu name, items lists exact link labels, verify is a unique visible heading selector whose text must include each label. Each item counts as a step (24 total). Optional memory=true on tour/read includes tab JS heap estimate. read with text waits for contained text. memory alone snapshots JS heap. Use only non-secret fields. Never open a new session when asked to reuse an existing one.",
            new {
                command = new { type = "string", @enum = Enum.GetNames(typeof(WebCommand)) },
                browser = new { type = "string", @enum = Enum.GetNames(typeof(Engine)) },
                url = Label, page = Label, origin = Label,
                steps = WebSteps
            }, "command")
    };

    internal static string StringField(Map map, string name)
    {
        object value;
        return map.TryGetValue(name, out value) ? value as string : null;
    }

    static string Read(Map map, string name, bool required = false)
    {
        string value = StringField(map, name);
        if ((map.ContainsKey(name) && value == null) || (required && value == null))
            throw new UserMessage("请提供文字参数 " + name + "。");
        return value;
    }

    static int Number(Map map, string name, int min, int max, int fallback)
    {
        object value;
        if (!map.TryGetValue(name, out value)) return fallback;
        if (!(value is int) || (int)value < min || (int)value > max)
            throw new UserMessage(name + " 需要在 " + min + " 至 " + max + " 之间。");
        return (int)value;
    }

    static bool Flag(Map map, string name)
    {
        if (!map.ContainsKey(name)) return false;
        if (!(map[name] is bool)) throw new UserMessage(name + " 只能填写 true 或 false。");
        return (bool)map[name];
    }

    static void Only(Map map, params string[] fields)
    {
        foreach (string key in map.Keys)
            if (Array.IndexOf(fields, key) < 0) throw new UserMessage("此操作不接受参数 " + key + "，请核对操作类型。");
    }

    static T Choice<T>(Map map, string field) where T : struct
    {
        string value = Read(map, field, true);
        if (!Enum.IsDefined(typeof(T), value)) throw new UserMessage("请从支持的选项中选择 " + field + "。");
        return (T)Enum.Parse(typeof(T), value);
    }

    internal static Request Parse(Map args)
    {
        Request request = new Request { Tool = Choice<Tool>(args, "name") };
        Map data = args.ContainsKey("arguments") ? args["arguments"] as Map : new Map();
        if (data == null) throw new UserMessage("请提供操作参数。");
        if (request.Tool == Tool.flow)
        {
            bool web = data.ContainsKey("origin");
            if (web == data.ContainsKey("expectedTitle")) throw new UserMessage("请只选择一个目标，填写完整窗口标题或网站来源。");
            if (web)
            {
                Only(data, "origin", "page", "browser", "steps");
                data = new Map(data);
                data["command"] = data.ContainsKey("page") ? "batch" : "reuse";
                request.Tool = Tool.web;
                request.Route = Browser.Shared(data) ? "shared" : "isolated";
            }
            else
            {
                Only(data, "expectedTitle", "activate", "steps", "after");
                request.Tool = Tool.run;
                request.Route = "desktop";
            }
        }
        if (request.Tool == Tool.status || request.Tool == Tool.metrics) { Only(data); return request; }
        if (request.Tool == Tool.web)
        {
            ValidateWeb(data);
            request.Web = data;
            return request;
        }
        if(data.ContainsKey("desktop")) {
            request.Target=Choice<Workspace>(data,"desktop");
            if (request.Target==Workspace.child) request.Payload=args;
        }
        if (request.Tool == Tool.windows)
        {
            request.Filter = Read(data, "filter");
            if (Flag(data, "inspect"))
            {
                Only(data, "desktop", "filter", "browser", "inspect", "controlFilter", "limit");
                if (String.IsNullOrWhiteSpace(request.Filter))
                    throw new UserMessage("请填写目标窗口的标题片段，以便读取控件。");
                request.After = Snapshot.controls;
                request.ControlFilter = Read(data, "controlFilter");
                request.Limit = Number(data, "limit", 1, MaxLimit, DefaultLimit);
            }
            else Only(data, "desktop", "filter", "browser", "inspect");
            if (data.ContainsKey("browser")) request.Browser = Choice<Engine>(data, "browser");
            return request;
        }
        request.ExpectedTitle = Read(data, "expectedTitle");
        if (request.Tool == Tool.run && !data.ContainsKey("window"))
        {
            if (String.IsNullOrWhiteSpace(request.ExpectedTitle))
                throw new UserMessage("请指定窗口编号或唯一的完整窗口标题。");
        }
        else ParseWindow(request, Read(data, "window", true));
        if (request.Tool == Tool.inspect)
        {
            Only(data, "desktop", "window", "expectedTitle", "filter", "limit", "screenshot", "since");
            request.Since = Read(data, "since");
            request.Limit = Number(data, "limit", 1, MaxLimit, DefaultLimit);
            request.Filter = Read(data, "filter");
            request.After = Flag(data, "screenshot") ? Snapshot.screenshot : Snapshot.controls;
            return request;
        }
        Only(data, "desktop", "window", "steps", "activate", "after", "expectedTitle");
        request.Activate = Flag(data, "activate");
        request.After = data.ContainsKey("after") ? Choice<Snapshot>(data, "after") : Snapshot.none;
        request.Limit = DefaultLimit;
        foreach (object item in Steps(data)) request.Steps.Add(ParseStep(item as Map));
        return request;
    }

    static void ParseWindow(Request request, string value)
    {
        string[] parts = value.Split(':');
        long handle;
        if (parts.Length != 2 || !UInt32.TryParse(parts[0], out request.Pid) || request.Pid == 0 ||
            !Int64.TryParse(parts[1], out handle) || handle <= 0)
            throw new UserMessage("请从窗口列表中选择目标窗口。");
        request.Handle = new IntPtr(handle);
    }

    static object[] Steps(Map data)
    {
        object[] steps = data.ContainsKey("steps") ? data["steps"] as object[] : null;
        if (steps == null || steps.Length == 0 || steps.Length > MaxSteps)
            throw new UserMessage("每批请安排 1 至 " + MaxSteps + " 个动作。");
        return steps;
    }

    static void ValidateWeb(Map data)
    {
        WebCommand cmd = Choice<WebCommand>(data, "command");
        if (cmd == WebCommand.open)
        {
            Only(data, "command", "url", "browser");
            if (data.ContainsKey("browser")) Choice<Engine>(data, "browser");
            Uri uri;
            if (!Uri.TryCreate(Read(data, "url", true), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) || uri.UserInfo.Length != 0)
                throw new UserMessage("请提供不带账号密码的 HTTP 或 HTTPS 网页地址。");
            data["url"] = uri.AbsoluteUri;
            return;
        }
        if (cmd == WebCommand.close || cmd == WebCommand.pages) { Only(data, "command"); return; }
        if (String.IsNullOrWhiteSpace(Read(data, "origin", true))) throw new UserMessage("请从网页列表选择来源。");
        if (cmd == WebCommand.reuse)
        {
            Only(data, "command", "browser", "origin", "steps");
            if (data.ContainsKey("browser")) Choice<Engine>(data, "browser");
        }
        else
        {
            if (String.IsNullOrWhiteSpace(Read(data, "page", true))) throw new UserMessage("请指定目标页。");
            if (cmd == WebCommand.release) { Only(data, "command", "page", "origin"); return; }
            Only(data, "command", "page", "origin", "steps");
        }
        List<Map> actions = new List<Map>();
        foreach (object item in Steps(data))
        {
            Map step = item as Map;
            if (step == null) throw new UserMessage("请提供网页操作步骤。");
            WebOperation op = Choice<WebOperation>(step, "op");
            bool needsText = op == WebOperation.fill || op == WebOperation.select;
            if (op == WebOperation.inspect || op == WebOperation.memory) Only(step, "op");
            else
            {
                if (op == WebOperation.tour) Only(step, "op", "selector", "text", "items", "verify", "memory", "timeoutMs");
                else if (op == WebOperation.read) Only(step, "op", "selector", "text", "memory", "timeoutMs");
                else if (needsText || op == WebOperation.wait) Only(step, "op", "selector", "text", "timeoutMs");
                else Only(step, "op", "selector", "timeoutMs");
                if (String.IsNullOrWhiteSpace(Read(step, "selector", true))) throw new UserMessage("请指定网页控件的 CSS 选择器。");
                string value = Read(step, "text", needsText);
                if (value != null && value.Length > MaxText) throw new UserMessage("请缩短输入内容，每步最多 " + MaxText + " 个字符。");
                step["timeoutMs"] = Number(step, "timeoutMs", 0, MaxWait, 2500);
                if (op == WebOperation.read || op == WebOperation.tour) Flag(step, "memory");
                if (op == WebOperation.tour)
                {
                    ExpandTour(data, step, value, actions);
                    continue;
                }
            }
            actions.Add(step);
        }
        if (actions.Count > MaxSteps) throw new UserMessage("每个巡览链接计一步，每批最多 " + MaxSteps + " 步。");
        data["steps"] = actions.ToArray();
    }

    static void ExpandTour(Map data, Map step, string menu, List<Map> actions)
    {
        if (!Browser.Shared(data)) throw new UserMessage("巡览需要先共享目标标签页。");
        if (String.IsNullOrWhiteSpace(menu) || String.IsNullOrWhiteSpace(Read(step, "verify", true)))
            throw new UserMessage("请指定菜单名称和目标页标题选择器。");
        object[] labels = step.ContainsKey("items") ? step["items"] as object[] : null;
        if (labels == null || labels.Length == 0 || labels.Length + actions.Count > MaxSteps)
            throw new UserMessage("请列出要点击的链接名称，每批共 1 至 " + MaxSteps + " 步。");
        foreach (object label in labels)
        {
            string name = label as string;
            if (String.IsNullOrWhiteSpace(name) || name.Length > MaxText)
                throw new UserMessage("请提供完整的菜单链接名称。");
            Map visit = new Map(step) { { "item", name } };
            visit.Remove("items");
            visit["op"] = "visit";
            actions.Add(visit);
        }
    }

    static Step ParseStep(Map data)
    {
        if (data == null) throw new UserMessage("请为每一步指定操作和参数。");
        Step step = new Step { Op = Choice<Operation>(data, "op") };
        switch (step.Op)
        {
            case Operation.type:
                Only(data, "op", "text");
                break;
            case Operation.key:
                Only(data, "op", "key");
                step.Keys = Input.ParseKeys(Read(data, "key", true));
                break;
            case Operation.click:
            case Operation.doubleClick:
            case Operation.scroll:
                if (step.Op == Operation.scroll)
                {
                    Only(data, "op", "x", "y", "ticks");
                    step.Ticks = Number(data, "ticks", -10, 10, 0);
                    if (step.Ticks == 0) throw new UserMessage("请指定非零滚动量。");
                }
                else Only(data, "op", "x", "y");
                step.X = Number(data, "x", 0, Int32.MaxValue, -1);
                step.Y = Number(data, "y", 0, Int32.MaxValue, -1);
                if (step.X < 0 || step.Y < 0) throw new UserMessage("请提供窗口内的 x 和 y 坐标。");
                break;
            default:
                if (step.Op == Operation.fill) Only(data, "op", "name", "automationId", "role", "timeoutMs", "text");
                else Only(data, "op", "name", "automationId", "role", "timeoutMs");
                step.Name = Read(data, "name");
                step.AutomationId = Read(data, "automationId");
                step.Role = Read(data, "role");
                if (String.IsNullOrEmpty(step.Name) && String.IsNullOrEmpty(step.AutomationId))
                    throw new UserMessage("请提供控件名称或控件编号。");
                step.Timeout = Number(data, "timeoutMs", 0, MaxWait, step.Op == Operation.wait ? 2500 : 0);
                break;
        }
        if (step.Op == Operation.fill || step.Op == Operation.type)
        {
            step.Text = Read(data, "text", true);
            if (step.Text.Length > MaxText || (step.Op == Operation.type && step.Text.Length == 0))
                throw new UserMessage("请核对输入内容，每步最多 " + MaxText + " 个字符。");
        }
        return step;
    }
}
