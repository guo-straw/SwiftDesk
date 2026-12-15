using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

[assembly: System.Reflection.AssemblyVersion("1.2.0.0")]

internal sealed class UserMessage : Exception
{
    internal UserMessage(string message) : base(message) {}
}

internal static class Server
{
    static readonly object Gate = new object();
    static readonly object Info = new { name = "SwiftDesk", version = "1.2.0" };
    static readonly object Capabilities = new { tools = new { listChanged = false } };
    static readonly string[] Legacy = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };
    static object current;
    static CancellationTokenSource cancel;
    static StreamWriter output;

    internal static string Encode(object data)
    {
        return new JavaScriptSerializer { MaxJsonLength = 16777216 }.Serialize(data);
    }

    static void Send(object message)
    {
        string json = Encode(message);
        lock (Gate) output.WriteLine(json);
    }

    static void Reply(object id, object result)
    {
        Send(new { jsonrpc = "2.0", id, result });
    }

    static void Error(object id, int code, string message)
    {
        Send(new { jsonrpc = "2.0", id, error = new { code, message } });
    }

    internal static Map Result(object data, bool failed, string png)
    {
        List<object> content = new List<object> { new Map {{"type","text"},{"text",Encode(data)}} };
        if (png != null) content.Add(new { type = "image", mimeType = "image/png", data = png });
        return new Map { { "content", content }, { "isError", failed } };
    }

    static void StartCall(object id, Map args)
    {
        Request request = Contract.Parse(args);
        lock (Gate)
        {
            if (cancel != null)
            {
                Reply(id, Result("上一项桌面操作仍在执行，请等待它结束。", true, null));
                return;
            }
            current = id;
            cancel = new CancellationTokenSource();
        }
        ThreadPool.QueueUserWorkItem(delegate {
            object result;
            try
            {
                result = Execute(request, cancel.Token);
            }
            catch (UserMessage e) { result = Result(e.Message, true, null); }
            catch (Exception) { result = Result("无法访问桌面，请确认已登录并解锁目标会话。", true, null); }
            lock (Gate)
            {
                cancel.Dispose();
                cancel = null;
                current = null;
                Reply(id, result);
            }
        });
    }

    static object Execute(Request request, CancellationToken token)
    {
        Feedback.Begin(request);
        bool failed = true;
        try
        {
            Map result = (Map)Activity.Execute(request,delegate {return Routed(request,token);});
            failed = (bool)result["isError"];
            return result;
        }
        finally { Feedback.Finish(failed,token.IsCancellationRequested); }
    }

    static object Routed(Request request, CancellationToken token)
    {
        Map result = (Map)DispatchTool(request,token);
        if (request.Route != null)
        {
            List<object> content = (List<object>)result["content"];
            Map block = (Map)content[0];
            Map body = new JavaScriptSerializer().DeserializeObject((string)block["text"]) as Map;
            body["route"] = request.Route;
            block["text"] = Encode(body);
        }
        return result;
    }

    static object DispatchTool(Request request, CancellationToken token)
    {
        if (request.Tool == Tool.status)
        {
            List<Map> shared=new List<Map>();
            string browserNotice=null;
            try {shared=TabBridge.Pages(token);}
            catch(UserMessage e){browserNotice=e.Message;}
            return Result(new { server = Info, petEnabled = Feedback.Enabled, child = ChildLink.State(), shared, browserNotice, isolated = Browser.Running,
                extensionFolder = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "extension") }, false, null);
        }
        if (request.Tool == Tool.web) return Browser.Call(request.Web, token);
        if (request.Target == Workspace.child) return ChildLink.Forward(request.Payload,token);
        return new Desktop(request, token).Execute();
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern int MessageBox(IntPtr hwnd, string text, string title, uint options);

    static void Single(string line, JavaScriptSerializer parser)
    {
        try
        {
            Map call = parser.DeserializeObject(line) as Map;
            if (call == null) throw new UserMessage("请输入包含工具名称及参数的 JSON 对象。");
            Request request = Contract.Parse(call);
            if (request.Tool == Tool.web && !Browser.Shared(request.Web))
                throw new UserMessage("单次调用仅支持已授权的共享页。独立浏览器请使用 MCP。");
            if (request.Tool == Tool.run || request.Tool == Tool.web)
            {
                const uint Confirm = 0x00000001 | 0x00000030 | 0x00000100 | 0x00010000;
                const int Ok = 1;
                string target = request.Tool == Tool.run ? (request.Target==Workspace.child?"子会话窗口 ":"主桌面窗口 ") + (request.Handle == IntPtr.Zero ? request.ExpectedTitle : request.Pid + ":" + request.Handle.ToInt64()) :
                    "已共享网页 " + (string)request.Web["origin"];
                Feedback.Confirm();
                if (MessageBox(IntPtr.Zero, "允许本次操作吗？目标为" + target + "。\n\n" + Encode(call),
                    "SwiftDesk · 单次调用", Confirm) != Ok)
                {
                    Feedback.CancelConfirm();
                    throw new UserMessage("已取消，未执行本批操作。");
                }
            }
            Map result = (Map)Execute(request, CancellationToken.None);
            Send(result);
            if ((bool)result["isError"]) Environment.ExitCode = 1;
        }
        catch (UserMessage e) { Send(Result(e.Message, true, null)); Environment.ExitCode = 1; }
        catch (Exception) { Send(Result("无法执行，请核对输入和共享状态。", true, null)); Environment.ExitCode = 1; }
    }

    static void Dispatch(Map message)
    {
        string method = Contract.StringField(message, "method");
        Map args = message.ContainsKey("params") ? message["params"] as Map : new Map();
        object id;
        if (!message.TryGetValue("id", out id))
        {
            if (method == "notifications/initialized" && Feedback.Enabled)
                PetWindow.Publish(new PetFrame(Pose.Idle,"待机"));
            if (method == "notifications/cancelled" && args != null)
                lock (Gate)
                    if (cancel != null && args.ContainsKey("requestId") && Object.Equals(args["requestId"], current))
                        cancel.Cancel();
            return;
        }
        if (args == null) { Error(id, -32602, "请求参数需要是对象。"); return; }
        switch (method)
        {
            case "initialize":
                string version = Contract.StringField(args, "protocolVersion");
                Reply(id, new { protocolVersion = Array.IndexOf(Legacy, version) >= 0 ? version : Legacy[0],
                    capabilities = Capabilities, serverInfo = Info,
                    instructions = "Use main by default, even if a child is connected. Prefer real foreground input via run or flow with exact expectedTitle. Stop on user takeover. Do not resume automatically. Do not open apps or change targets on a miss. Read a named window with windows(filter, inspect=true). Use inspect(since=revision) for changes. End known workflows with a wait for the success state instead of a full snapshot. Check completed and pending before any retry. Only when the user explicitly requests the Windows child session, first verify child.ready and pass desktop=child on windows, inspect and run. Never silently switch desktops. For existing sessions verify the target with status and windows. Use run on the current visible page for real input. Web and flow by origin use DOM. Use DOM writes only on explicit request. Use open only for an isolated session. For explicitly requested DOM menu tours use a single tour step with explicit items and a heading selector. Sharing is automatic on normal HTTP(S) tabs. Only act on user-requested targets." });
                break;
            case "resources/list": Reply(id, new { resources = new object[0] }); break;
            case "resources/templates/list": Reply(id, new { resourceTemplates = new object[0] }); break;
            case "ping": Reply(id, new Map()); break;
            case "tools/list": Reply(id, new { tools = Contract.Tools }); break;
            case "tools/call":
                try { StartCall(id, args); }
                catch (UserMessage e) { Error(id, -32602, e.Message); }
                break;
            default: Error(id, -32601, "没有此操作，请刷新工具列表。"); break;
        }
    }

    static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == TabBridge.Extension) { TabBridge.Host(); return; }
        Native.SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (args.Length == 1 && (args[0] == "--pet-resident" || args[0] == "--pet-stop"))
        {
            Thread host = new Thread(delegate() { PetWindow.Stay(args[0] == "--pet-stop"); });
            host.SetApartmentState(ApartmentState.STA);
            host.Start();
            host.Join();
            return;
        }
        if (args.Length == 1 && args[0] == "--pet-preview")
        {
            Thread preview = new Thread(delegate() { new PetWindow(true).Run(); });
            preview.SetApartmentState(ApartmentState.STA);
            preview.Start();
            preview.Join();
            return;
        }
        UTF8Encoding utf8 = new UTF8Encoding(false);
        output = new StreamWriter(Console.OpenStandardOutput(), utf8) { AutoFlush = true, NewLine = "\n" };
        StreamReader input = new StreamReader(Console.OpenStandardInput(), utf8);
        JavaScriptSerializer parser = new JavaScriptSerializer();
        if (args.Length > 0)
        {
            if (args[0] == "--child-worker" && args.Length==3) {
                uint child;
                int parent;
                if (UInt32.TryParse(args[1],out child) && Int32.TryParse(args[2],out parent))
                    ChildLink.Serve(child,parent);
                return;
            }
            if (args[0] == "--status") Single("{\"name\":\"status\"}", parser);
            else if (args[0] == "--once") Single(input.ReadToEnd(), parser);
            else Environment.ExitCode = 2;
            return;
        }
        string line;
        while ((line = input.ReadLine()) != null)
        {
            if (String.IsNullOrWhiteSpace(line)) continue;
            try
            {
                Map message = parser.DeserializeObject(line) as Map;
                if (message == null) Error(null, -32600, "请发送一条完整的请求。");
                else Dispatch(message);
            }
            catch (ArgumentException) { Error(null, -32700, "无法读取请求内容。"); }
            catch (InvalidOperationException) { Error(null, -32600, "无法识别此请求。"); }
        }
        lock (Gate) if (cancel != null) cancel.Cancel();
        Browser.Shutdown();
    }
}
