using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Map = System.Collections.Generic.Dictionary<string, object>;

internal static class Browser
{
    const int Escape = 27, StopMs = 25000;
    static Process worker;
    static readonly object Gate = new object();

    internal static bool Running { get { lock (Gate) return worker != null && !worker.HasExited; } }

    internal static bool Shared(Map request)
    {
        string command = (string)request["command"];
        string page = Contract.StringField(request, "page");
        return command == "reuse" || command == "release" || (page != null && page.StartsWith("shared:", StringComparison.Ordinal));
    }

    static Process Connect(string command)
    {
        lock (Gate)
        {
            if (worker != null && !worker.HasExited) return worker;
            if (worker != null) { worker.Dispose(); worker = null; }
            if (command != "open") return null;
            string node = Environment.GetEnvironmentVariable("SWIFTDESK_NODE");
            if (String.IsNullOrWhiteSpace(node) || !File.Exists(node))
                throw new UserMessage("请在 SwiftDesk 配置中指定本机 Node.js 程序路径。");
            ProcessStartInfo start = new ProcessStartInfo(node, "Browser.cjs") {
                WorkingDirectory = AppDomain.CurrentDomain.BaseDirectory,
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                StandardOutputEncoding = new UTF8Encoding(false), CreateNoWindow = true
            };
            start.EnvironmentVariables.Remove("NODE_OPTIONS");
            worker = Process.Start(start);
            return worker;
        }
    }

    static void Write(Process child, string line)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(line + "\n");
        Stream pipe = child.StandardInput.BaseStream;
        pipe.Write(bytes, 0, bytes.Length);
        pipe.Flush();
    }

    internal static object Call(Map request, CancellationToken token)
    {
        if (Shared(request)) return TabBridge.Call(request, token);
        string command = (string)request["command"];
        try
        {
            Process child = Connect(command);
            if (child == null)
            {
                if (command == "batch") throw new UserMessage("请先用 open 打开独立浏览器。");
                return Server.Result(new { pages = new object[0], running = false }, false, null);
            }
            Write(child, Server.Encode(request));
            Stopwatch clock = Stopwatch.StartNew();
            bool stopping = false;
            Map response;
            do
            {
                Task<string> line = child.StandardOutput.ReadLineAsync();
                while (!line.Wait(25))
                {
                    if (!stopping && (token.IsCancellationRequested || Native.GetAsyncKeyState(Escape) < 0))
                    {
                        Feedback.Pause("已请求停止");
                        Write(child, "{\"command\":\"stop\"}");
                        stopping = true;
                    }
                    if (clock.ElapsedMilliseconds >= StopMs) throw new UserMessage("网页响应超时，请核对已完成的操作。");
                }
                if (line.Result == null) throw new UserMessage("浏览器连接已断开，请重新打开测试页。");
                response = new JavaScriptSerializer().DeserializeObject(line.Result) as Map;
            } while (Feedback.Progress(response));
            if (response.ContainsKey("ended")) Shutdown();
            return Server.Result(response, response.ContainsKey("message"), null);
        }
        catch (UserMessage) { Shutdown(); throw; }
        catch (Exception)
        {
            Shutdown();
            throw new UserMessage("无法连接独立浏览器，请检查 Node.js 与浏览器安装情况。");
        }
    }

    internal static void Shutdown()
    {
        lock (Gate)
        {
            if (worker == null) return;
            worker.StandardInput.Close();
            worker.Dispose();
            worker = null;
        }
    }
}
