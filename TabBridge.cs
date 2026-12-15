using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class TabBridge
{
    internal const string Extension = "chrome-extension://oneokjbhobngkfldklnafejlejabegge/";
    const int Escape = 27, MaxFrame = 1024 * 1024;
    static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
    static readonly SecurityIdentifier User = WindowsIdentity.GetCurrent().User;

    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle handle, out int pid);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle handle, out int pid);

    static string Name(Engine engine)
    {
        return "SwiftDesk.Tab.v4." + User.Value + "." + Process.GetCurrentProcess().SessionId + "." + engine;
    }

    internal static bool SameProgram(PipeStream pipe, bool host, int expectedSession=-1)
    {
        int pid;
        bool found = host ? GetNamedPipeClientProcessId(pipe.SafePipeHandle, out pid)
            : GetNamedPipeServerProcessId(pipe.SafePipeHandle, out pid);
        if (!found) return false;
        using (Process other = Process.GetProcessById(pid))
            return (expectedSession<0 || other.SessionId==expectedSession) && String.Equals(other.MainModule.FileName, typeof(Server).Assembly.Location, StringComparison.OrdinalIgnoreCase);
    }

    // 浏览器使用小端长度前缀，本机调用端使用单行 JSON。
    static string Receive(BinaryReader input)
    {
        int length = input.ReadInt32();
        if (length < 1 || length > MaxFrame) throw new InvalidDataException();
        byte[] bytes = input.ReadBytes(length);
        if (bytes.Length != length) throw new EndOfStreamException();
        return Utf8.GetString(bytes);
    }

    static void Post(BinaryWriter output, string line)
    {
        byte[] data = Utf8.GetBytes(line);
        if (data.Length > MaxFrame) throw new InvalidDataException();
        output.Write(data.Length);
        output.Write(data);
        output.Flush();
    }

    internal static void Host()
    {
        BinaryReader input = new BinaryReader(Console.OpenStandardInput(), Utf8);
        BinaryWriter output = new BinaryWriter(Console.OpenStandardOutput(), Utf8);
        try
        {
            Map hello = new JavaScriptSerializer().DeserializeObject(Receive(input)) as Map;
            string version = Contract.StringField(hello, "version");
            if (version != "0.4.0" && version != "0.4.1") return;
            Engine engine = (Engine)Enum.Parse(typeof(Engine), (string)hello["browser"]);
            PipeSecurity security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.AddAccessRule(new PipeAccessRule(User, PipeAccessRights.FullControl, AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
                PipeAccessRights.FullControl, AccessControlType.Deny));
            using (Mutex owner = new Mutex(false, @"Local\" + Name(engine)))
            {
                bool acquired;
                try { acquired = owner.WaitOne(0); }
                catch (AbandonedMutexException) { acquired = true; }
                if (!acquired) return;
                Task<string> next = Task.Run(() => Receive(input));
                bool ready = false;
                while (true)
                {
                    using (NamedPipeServerStream server = new NamedPipeServerStream(Name(engine), PipeDirection.InOut, 1,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 8192, 8192, security))
                    {
                        Task connection = Task.Factory.FromAsync(server.BeginWaitForConnection, server.EndWaitForConnection, null);
                        if (!ready) { Post(output, "{\"command\":\"ready\"}"); ready = true; }
                        if (Task.WaitAny(connection, next) != 0) return;
                        connection.GetAwaiter().GetResult();
                        if (!SameProgram(server, true)) continue;
                        StreamReader reader = new StreamReader(server, Utf8);
                        string line = reader.ReadLine();
                        if (line == null) continue;
                        Post(output, line);
                        Task<string> stop = reader.ReadLineAsync();
                        bool stopped = false;
                        for (;;)
                        {
                            if (!stopped && Task.WaitAny(next, stop) == 1)
                            {
                                Post(output, "{\"command\":\"stop\"}");
                                stopped = true;
                            }
                            string reply = next.GetAwaiter().GetResult();
                            next = Task.Run(() => Receive(input));
                            bool progress = reply.StartsWith("{\"swiftProgress\":",StringComparison.Ordinal);
                            byte[] result = Utf8.GetBytes(reply + "\n");
                            try
                            {
                                server.Write(result,0,result.Length);
                                if (!progress) server.WaitForPipeDrain();
                            }
                            catch (IOException)
                            {
                                if (progress) return;
                            }
                            if (!progress) break;
                        }
                    }
                }
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        catch (InvalidOperationException) { }
    }

    static Map Exchange(Engine engine, object data, CancellationToken token, bool discovery)
    {
        try
        {
            using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", Name(engine),
                PipeDirection.InOut, PipeOptions.Asynchronous, TokenImpersonationLevel.Identification))
            {
                pipe.Connect(discovery ? 50 : 350);
                if (!SameProgram(pipe, false)) throw new UserMessage("共享端与当前版本不同，请重新授权标签页。");
                StreamWriter writer = new StreamWriter(pipe, Utf8) { AutoFlush = true };
                writer.WriteLine(Server.Encode(data));
                StreamReader reader = new StreamReader(pipe, Utf8);
                Stopwatch elapsed = Stopwatch.StartNew();
                bool stop = false;
                Map frame;
                do
                {
                    Task<string> response = reader.ReadLineAsync();
                    while (!response.Wait(35))
                    {
                        if (!stop && (token.IsCancellationRequested || Native.GetAsyncKeyState(Escape) < 0))
                        {
                            if (!discovery) Feedback.Pause("已请求停止");
                            writer.WriteLine("stop");
                            stop = true;
                        }
                        if (elapsed.ElapsedMilliseconds > (discovery ? 1200 : 23000)) throw new TimeoutException();
                    }
                    if (response.Result == null) throw new EndOfStreamException();
                    frame = new JavaScriptSerializer().DeserializeObject(response.Result) as Map;
                } while (Feedback.Progress(frame));
                return frame;
            }
        }
        catch (TimeoutException)
        {
            if (discovery) return null;
            throw new UserMessage("共享页未响应，请查看当前操作进度，避免重复提交。");
        }
        catch (UserMessage) { throw; }
        catch (Exception) { throw new UserMessage("连接已断开，请检查共享状态和已完成操作。"); }
    }

    internal static List<Map> Pages(CancellationToken token, string browser = null)
    {
        List<Map> pages = new List<Map>();
        foreach (Engine engine in Enum.GetValues(typeof(Engine)))
        {
            if (browser != null && browser != engine.ToString()) continue;
            Map page = Exchange(engine, new { command = "pages" }, token, true);
            if (page != null && page.ContainsKey("page")) pages.Add(page);
        }
        return pages;
    }

    internal static object Call(Map request, CancellationToken token)
    {
        string id = Contract.StringField(request, "page");
        Engine engine;
        if (id == null)
        {
            string browser = Contract.StringField(request, "browser");
            List<Map> matches = Pages(token,browser).FindAll(p => (string)p["origin"] == (string)request["origin"]);
            if (matches.Count == 0) throw new UserMessage("当前没有共享这个网站。请切回目标页，若图标显示 OFF 则点击恢复。");
            if (matches.Count > 1) throw new UserMessage("两个浏览器都共享了该网站，请指定 chrome 或 edge。");
            id = (string)matches[0]["page"];
            request["command"] = "batch";
            request["page"] = id;
        }
        string[] parts = id.Split(':');
        if (parts.Length != 3 || parts[0] != "shared" || !Enum.TryParse(parts[1], out engine) || !Enum.IsDefined(typeof(Engine), engine))
            throw new UserMessage("请选择 status 中列出的共享页。");
        if (token.IsCancellationRequested) throw new UserMessage("已取消网页操作。");
        Map result = Exchange(engine, request, token, false);
        if (result.ContainsKey("paused")) Feedback.Pause("共享已暂停");
        return Server.Result(result, result.ContainsKey("message"), null);
    }
}
