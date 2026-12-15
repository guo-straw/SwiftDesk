using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;

internal sealed class LoginApp
{
    public string app {get;set;}
    public string path {get;set;}
    public string[] folders {get;set;}
    public string[] executables {get;set;}
    public string[] companions {get;set;}
    static string Full(string value){return Environment.ExpandEnvironmentVariables(value);}
    internal bool Matches(string file)
    {
        if(string.Equals(file,Full(path),StringComparison.OrdinalIgnoreCase))return true;
        if(companions!=null && companions.Any(s=>string.Equals(file,Full(s),StringComparison.OrdinalIgnoreCase)))return true;
        return folders!=null && executables.Contains(Path.GetFileName(file),StringComparer.OrdinalIgnoreCase)
            && folders.Any(s=>file.StartsWith(Full(s),StringComparison.OrdinalIgnoreCase));
    }
}
internal static class LoginCleanup
{
    const int StartupSeconds=90;
    const int LaunchGraceSeconds=15;
    const int SweepMilliseconds=2500;
    [DllImport("wtsapi32.dll")] static extern bool WTSGetChildSessionId(out uint id);
    static readonly int Parent=Process.GetCurrentProcess().SessionId;
    static readonly string DirectoryPath=AppDomain.CurrentDomain.BaseDirectory;
    static readonly string LocalConfig=Path.Combine(DirectoryPath,"LoginApps.json");
    static readonly LoginApp[] Apps=!File.Exists(LocalConfig) ? new LoginApp[0] : new JavaScriptSerializer().Deserialize<LoginApp[]>(
        File.ReadAllText(LocalConfig));
    static bool IsChild(int target)
    {
        uint actual;
        return target>0 && target!=Parent && WTSGetChildSessionId(out actual) && target==actual;
    }
    internal static Process Anchor(int target)
    {
        return Process.GetProcessesByName("winlogon").FirstOrDefault(p=>p.SessionId==target);
    }
    internal static string GateName(int child,Process anchor)
    {
        return @"Local\SwiftDesk.LoginClean."+child+"."+anchor.Id;
    }
    static List<Tuple<Process,string>> Select(int target,DateTime from)
    {
        List<Tuple<Process,string>> selected=new List<Tuple<Process,string>>();
        foreach(Process p in Process.GetProcesses()){
            try {
                if(p.SessionId!=target || p.StartTime.ToUniversalTime()<from || p.StartTime.ToUniversalTime()>from.AddSeconds(StartupSeconds))continue;
                string file=p.MainModule.FileName;
                LoginApp app=Apps.FirstOrDefault(a=>a.Matches(file));
                if(app!=null)selected.Add(Tuple.Create(p,app.app));
            }catch(InvalidOperationException){}catch(System.ComponentModel.Win32Exception){}
        }
        return selected;
    }
    internal static int Clean(int target,bool preview,bool firstLogin,Action<string> log)
    {
        if(!IsChild(target))return 2;
        using(Process anchor=Anchor(target)) {
            if(anchor==null)return 2;
            DateTime from=anchor.StartTime.ToUniversalTime();
            if(firstLogin && DateTime.UtcNow>from.AddSeconds(LaunchGraceSeconds))return 3;
            using(Mutex gate=new Mutex(false,GateName(target,anchor))) {
                if(!gate.WaitOne(0))return 4;
                try {
                    int stopped=0;
                    HashSet<string> handled=new HashSet<string>();
                    DateTime deadline=from.AddSeconds(StartupSeconds);
                    while(true) {
                        bool finalSweep=!firstLogin || DateTime.UtcNow>=deadline;
                        if(firstLogin && finalSweep)log("登录窗口结束，复查延迟自启的应用");
                        if(anchor.HasExited || !IsChild(target))return 2;
                        List<Tuple<Process,string>> batch=Select(target,from);
                        HashSet<string> thisPass=new HashSet<string>();
                        foreach(Tuple<Process,string> row in batch) {
                            using(Process p=row.Item1){
                                if(!finalSweep && handled.Contains(row.Item2))continue;
                                if(preview) {log("候选 "+row.Item2+" "+p.Id);continue;}
                                try {
                                    if(p.HasExited)continue;
                                    if(anchor.HasExited || !IsChild(target))return 2;
                                    p.Kill();
                                    thisPass.Add(row.Item2);
                                    stopped++;
                                    log("子会话 "+target+" 已结束登录实例 "+row.Item2+" "+p.Id);
                                }catch(InvalidOperationException){}
                                catch(System.ComponentModel.Win32Exception){log("无法结束 "+row.Item2+" "+p.Id);}
                            }
                        }
                        handled.UnionWith(thisPass);
                        if(finalSweep)break;
                        Thread.Sleep(SweepMilliseconds);
                    }
                    log("清理结束，结束的登录进程数 "+stopped);
                    return 0;
                }finally{gate.ReleaseMutex();}
            }
        }
    }
    internal static void AtLogin(int target,Action<string> log)
    {
        if(Apps.Length==0)return;
        Thread cleanup=new Thread(delegate(){
            int code=Clean(target,false,true,log);
            if(code!=0)log("跳过登录清理，状态 "+code);
        });
        cleanup.IsBackground=true;
        cleanup.Start();
    }
}
