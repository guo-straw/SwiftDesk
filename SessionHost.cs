using System;
using System.Drawing;
using System.Windows.Forms;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Reflection;

[ComImport, Guid("302D8188-0052-4807-806A-362B628F9AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IChildProperties
{
    void Put([MarshalAs(UnmanagedType.BStr)] string key, [In,MarshalAs(UnmanagedType.Struct)] ref object value);
    [return:MarshalAs(UnmanagedType.Struct)] object Get([MarshalAs(UnmanagedType.BStr)] string key);
}

internal sealed class SessionView : AxHost
{
    public SessionView() : base("A0C63C30-F08D-4AB4-907C-34905D770C7D") {}
    internal object Api { get {return GetOcx();} }
    internal object Call(string name, BindingFlags mode, params object[] args)
    {
        try { return Api.GetType().InvokeMember(name,mode,null,Api,args); }
        catch(TargetInvocationException e){throw new InvalidOperationException(name,e.InnerException);}
    }
    internal void ConnectLocal()
    {
        IChildProperties settings=(IChildProperties)Api;
        Call("Server",BindingFlags.SetProperty,"localhost");
        object child=true;
        settings.Put("ConnectToChildSession",ref child);
        if (!(bool)settings.Get("ConnectToChildSession")) throw new InvalidOperationException("Child mode unavailable");
        Call("DesktopWidth",BindingFlags.SetProperty,1280);
        Call("DesktopHeight",BindingFlags.SetProperty,800);
        Call("ColorDepth",BindingFlags.SetProperty,32);
        object advanced=Call("AdvancedSettings7",BindingFlags.GetProperty);
        advanced.GetType().InvokeMember("EnableCredSspSupport",BindingFlags.SetProperty,null,advanced,new object[]{true});
        foreach(string key in new[]{"RedirectClipboard","RedirectDrives","RedirectPrinters","RedirectSmartCards","EnableAutoReconnect"})
            advanced.GetType().InvokeMember(key,BindingFlags.SetProperty,null,advanced,new object[]{false});
        advanced.GetType().InvokeMember("SmartSizing",BindingFlags.SetProperty,null,advanced,new object[]{true});
        Call("Connect",BindingFlags.InvokeMethod);
    }
}

internal sealed class SessionHost : Form
{
    [DllImport("wtsapi32.dll",SetLastError=true)] internal static extern bool WTSGetChildSessionId(out uint session);
    [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSIsChildSessionsEnabled(out bool enabled);
    readonly SessionView view=new SessionView {Dock=DockStyle.Fill};
    readonly Label status=new Label {Dock=DockStyle.Top,Height=40,TextAlign=ContentAlignment.MiddleLeft,Padding=new Padding(12,0,0,0)};
    readonly System.Windows.Forms.Timer poll=new System.Windows.Forms.Timer {Interval=350};
    readonly Stopwatch elapsed=Stopwatch.StartNew();
    readonly string trace;
    uint session;
    string previous;
    SessionHost(string file)
    {
        trace=file;
        Text="SwiftDesk 1.0.0  |  本机子会话";
        ClientSize=new Size(720,490);
        Font=new Font("Microsoft YaHei UI",10);
        StartPosition=FormStartPosition.Manual;
        Location=new Point(Math.Max(10,Screen.PrimaryScreen.WorkingArea.Right-760),75);
        BackColor=Color.FromArgb(18,44,57); ForeColor=Color.White;
        Controls.Add(view);Controls.Add(status);
        Shown+=delegate { BeginInvoke(new Action(Start)); };
        poll.Tick+=delegate { Check(); };
    }
    void Log(string text)
    {
        if(text==previous)return;
        previous=text;
        status.Text=text;
        File.AppendAllText(trace,elapsed.ElapsedMilliseconds+" "+text+Environment.NewLine,System.Text.Encoding.UTF8);
    }
    void Start()
    {
        try {
            bool enabled;
            uint id;
            if (!WTSIsChildSessionsEnabled(out enabled)||!enabled) {Log("请先启用 Windows 子会话。");return;}
            if (WTSGetChildSessionId(out id)) {Log("已有子会话，请先确认其归属。");return;}
            Log("正在建立本机子会话");
            view.ConnectLocal();
            poll.Start();
        }catch(Exception e){ Failure(e); }
    }
    void Failure(Exception e)
    {
        poll.Stop();
        Log("连接未完成，请查看诊断记录。");
        File.AppendAllText(trace,e.ToString()+Environment.NewLine);
        Close();
    }
    void Check()
    {
        try {
            uint id;
            int state=Convert.ToInt32(view.Call("Connected",BindingFlags.GetProperty));
            if (state==0) {
                Log("连接已断开，原因 "+view.Call("ExtendedDisconnectReason",BindingFlags.GetProperty));
                poll.Stop();
                Close();
            } else if (WTSGetChildSessionId(out id) && id!=0 && id!=UInt32.MaxValue && id!=Process.GetCurrentProcess().SessionId) {
                if(session==0) LoginCleanup.AtLogin((int)id,delegate(string entry){
                    File.AppendAllText(trace+".startup",DateTime.Now.ToString("s")+" "+entry+Environment.NewLine,System.Text.Encoding.UTF8);
                });
                session=id;
                Log("本机子会话 "+id+"   连接状态 "+state);
            } else Log("连接中，状态 "+state);
        } catch(Exception e){Failure(e);}
    }
    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        poll.Stop();
        Log("预览结束 "+session);
        base.OnFormClosed(e);
    }
    [STAThread] static void Main(string[] args)
    {
        if(args.Length==3 && args[0]=="--worker"){
            int target,parent;
            if(!Int32.TryParse(args[1],out target) || !Int32.TryParse(args[2],out parent) ||
               target==parent || target<=0 || target!=Process.GetCurrentProcess().SessionId)return;
            string exe=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"SwiftDesk.exe");
            Process.Start(new ProcessStartInfo(exe,"--child-worker "+target+" "+parent){
                UseShellExecute=false, CreateNoWindow=true
            }).Dispose();
            return;
        }
        if(args.Length==3 && (args[0]=="--list-login" || args[0]=="--clean-login")){
            int childId;
            if(!Int32.TryParse(args[1],out childId)){Environment.ExitCode=2;return;}
            Environment.ExitCode=LoginCleanup.Clean(childId,args[0]=="--list-login",false,delegate(string line){
                File.AppendAllText(args[2],line+Environment.NewLine,System.Text.Encoding.UTF8);
            });
            return;
        }
        if(args.Length==0 || args[0]!="--use-child"){Environment.ExitCode=2;return;}
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.Run(new SessionHost(args.Length>1?args[1]:Path.Combine(Path.GetTempPath(),"SwiftDesk-session.log")));
    }
}
