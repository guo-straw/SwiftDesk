using System;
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
using Map = System.Collections.Generic.Dictionary<string,object>;

internal static class ChildLink
{
    const int StopMs=25000, PollMs=35, IdleMs=900000, Escape=27;
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false);
    static readonly SecurityIdentifier User=WindowsIdentity.GetCurrent().User;
    [DllImport("wtsapi32.dll")] static extern bool WTSGetChildSessionId(out uint session);
    [DllImport("wtsapi32.dll")] static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)] static extern bool WaitNamedPipe(string name,int timeout);

    static string Name(uint id)
    {
        return "SwiftDesk.Child.v5."+User.Value+"."+id;
    }

    internal static object State()
    {
        bool enabled;
        bool known=WTSIsChildSessionsEnabled(out enabled);
        uint id;
        bool found=WTSGetChildSessionId(out id) && id!=0 && id!=UInt32.MaxValue;
        return new { enabled=known?(bool?)enabled:null, parent=Process.GetCurrentProcess().SessionId,
            session=found?(uint?)id:null, ready=found && WaitNamedPipe(@"\\.\pipe\"+Name(id),1) };
    }

    internal static object Forward(Map payload,CancellationToken token)
    {
        uint id;
        if(!WTSGetChildSessionId(out id) || id==0 || id==UInt32.MaxValue || id==Process.GetCurrentProcess().SessionId)
            throw new UserMessage("未连接独立桌面，请先启动本机子会话。主桌面未执行操作。");
        try {
            using (NamedPipeClientStream pipe=new NamedPipeClientStream(".",Name(id),PipeDirection.InOut,
                PipeOptions.Asynchronous,TokenImpersonationLevel.Identification)) {
                pipe.Connect(600);
                if(!TabBridge.SameProgram(pipe,false,(int)id)) throw new UserMessage("请确认子会话运行的是同一版 SwiftDesk。");
                StreamWriter writer=new StreamWriter(pipe,Utf8){AutoFlush=true};
                writer.WriteLine(Server.Encode(payload));
                Task<string> read=new StreamReader(pipe,Utf8).ReadLineAsync();
                Stopwatch watch=Stopwatch.StartNew();
                bool stopping=false;
                while(!read.Wait(PollMs)) {
                    if(!stopping && (token.IsCancellationRequested || Native.GetAsyncKeyState(Escape)<0)) {
                        stopping=true;
                        writer.WriteLine("cancel");
                    }
                    if(watch.ElapsedMilliseconds>StopMs)throw new TimeoutException();
                }
                if(read.Result==null) throw new EndOfStreamException();
                return new JavaScriptSerializer{MaxJsonLength=16777216}.DeserializeObject(read.Result);
            }
        } catch(UserMessage){throw;}
        catch(Exception){ throw new UserMessage("子会话执行端未响应，请检查连接和已完成的步骤。不会转到主桌面。"); }
    }

    internal static void Serve(uint id,int parent)
    {
        if(id==0 || id==parent || id!=Process.GetCurrentProcess().SessionId)return;
        PipeSecurity acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),
            PipeAccessRights.FullControl,AccessControlType.Deny));
        while(true) {
            using(NamedPipeServerStream channel=new NamedPipeServerStream(Name(id),PipeDirection.InOut,1,
                PipeTransmissionMode.Byte,PipeOptions.Asynchronous,8192,8192,acl)) {
                Task accept=Task.Factory.FromAsync(channel.BeginWaitForConnection,channel.EndWaitForConnection,null);
                if(!accept.Wait(IdleMs))return;
                if(!TabBridge.SameProgram(channel,true,parent))continue;
                StreamReader reader=new StreamReader(channel,Utf8);
                string line=reader.ReadLine();
                if(line==null)continue;
                Map input=new JavaScriptSerializer().DeserializeObject(line) as Map;
                Request request=Contract.Parse(input);
                if(request.Target!=Workspace.child)continue;
                using(CancellationTokenSource cancel=new CancellationTokenSource()) {
                    Task<string> stop=reader.ReadLineAsync();
                    using(System.Threading.Timer timer=new System.Threading.Timer(delegate {
                        if(stop.IsCompleted && !cancel.IsCancellationRequested)cancel.Cancel();
                    },null,PollMs,PollMs)) {
                        object result=new Desktop(request,cancel.Token).Execute();
                        try {
                            StreamWriter writer=new StreamWriter(channel,Utf8){AutoFlush=true};
                            writer.WriteLine(Server.Encode(result));
                            channel.WaitForPipeDrain();
                        }catch(IOException){}
                        using(ManualResetEvent ended=new ManualResetEvent(false)) {
                            timer.Dispose(ended);
                            ended.WaitOne();
                        }
                    }
                }
            }
        }
    }
}
