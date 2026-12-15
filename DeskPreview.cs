using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

internal sealed class DeskPreview : Form
{
    const int FrameMs=250, ImageWidth=640, Header=38, MaxFrame=2097152;
    const int NoActivate=0x08000000, NoActivateResult=3, MouseActivate=0x21, HitTest=0x84;
    const int Caption=2, BottomRight=17;
    static readonly SecurityIdentifier User=WindowsIdentity.GetCurrent().User;
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern bool GetCursorInfo(ref CursorInfo cursor);
    [DllImport("user32.dll")] static extern bool DrawIcon(IntPtr hdc,int x,int y,IntPtr icon);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe,out int id);
    [DllImport("kernel32.dll")] static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe,out int id);
    [DllImport("wtsapi32.dll")] static extern bool WTSGetChildSessionId(out uint id);
    [StructLayout(LayoutKind.Sequential)] struct CursorInfo {public int size,flags;public IntPtr cursor;public int x,y;}
    static string Channel(int parent,int child){return "SwiftDesk.Preview.v5."+User.Value+"."+parent+"."+child;}
    static bool Peer(PipeStream pipe,bool host,int expected)
    {
        int id;
        if(!(host?GetNamedPipeClientProcessId(pipe.SafePipeHandle,out id):GetNamedPipeServerProcessId(pipe.SafePipeHandle,out id)))return false;
        using(Process p=Process.GetProcessById(id))
            return p.SessionId==expected && String.Equals(p.MainModule.FileName,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase);
    }
    static void StreamDesktop(int parent,int child)
    {
        PipeSecurity acl=new PipeSecurity();
        acl.SetAccessRuleProtection(true,false);
        acl.AddAccessRule(new PipeAccessRule(User,PipeAccessRights.FullControl,AccessControlType.Allow));
        acl.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid,null),PipeAccessRights.FullControl,AccessControlType.Deny));
        using(NamedPipeServerStream server=new NamedPipeServerStream(Channel(parent,child),PipeDirection.InOut,1,
                    PipeTransmissionMode.Byte,PipeOptions.Asynchronous,32768,32768,acl)){
            IAsyncResult accept=server.BeginWaitForConnection(null,null);
            if(!accept.AsyncWaitHandle.WaitOne(30000))return;
            server.EndWaitForConnection(accept);
            if(!Peer(server,true,parent))return;
            Rectangle area=Screen.PrimaryScreen.Bounds;
            using(Bitmap full=new Bitmap(area.Width,area.Height,PixelFormat.Format24bppRgb))
            using(Bitmap small=new Bitmap(ImageWidth,ImageWidth*area.Height/area.Width,PixelFormat.Format24bppRgb))
            using(Graphics g=Graphics.FromImage(full))
            using(Graphics scaled=Graphics.FromImage(small))
            using(MemoryStream buffer=new MemoryStream())
            using(BinaryWriter writer=new BinaryWriter(server)){
                scaled.InterpolationMode=InterpolationMode.Bilinear;
                while(server.ReadByte()==1) {
                    g.CopyFromScreen(area.Location,Point.Empty,area.Size,CopyPixelOperation.SourceCopy);
                    CursorInfo cur=new CursorInfo{size=Marshal.SizeOf(typeof(CursorInfo))};
                    if(GetCursorInfo(ref cur)&&cur.flags==1){
                        IntPtr dc=g.GetHdc();
                        DrawIcon(dc,cur.x-area.Left,cur.y-area.Top,cur.cursor);
                        g.ReleaseHdc(dc);
                    }
                    scaled.DrawImage(full,0,0,small.Width,small.Height);
                    buffer.SetLength(0);
                    small.Save(buffer,ImageFormat.Jpeg);
                    writer.Write((int)buffer.Length);
                    writer.Write(buffer.GetBuffer(),0,(int)buffer.Length);
                    writer.Flush();
                }
            }
        }
    }

    readonly int parent,child;
    readonly Font label=new Font("Microsoft YaHei UI",9,FontStyle.Bold);
    readonly Font detail=new Font("Microsoft YaHei UI",9);
    readonly Font icon=new Font("Segoe UI Symbol",12);
    Bitmap frame;
    int frames;
    bool paused;
    volatile bool hidden;
    string notice="正在接收本机画面…";
    DeskPreview(int p,int c)
    {
        parent=p;child=c;
        Text="SwiftDesk 1.2.0 | 实时预览";
        FormBorderStyle=FormBorderStyle.None;
        StartPosition=FormStartPosition.Manual;
        ClientSize=new Size(562,390);
        MinimumSize=new Size(372,274);
        Rectangle desk=Screen.PrimaryScreen.WorkingArea;
        Location=new Point(desk.Right-Width-22,desk.Top+36);
        DoubleBuffered=true;
        TopMost=true;
        BackColor=Color.FromArgb(17,33,48);
        Shown+=delegate{new Thread(Watch){IsBackground=true}.Start();};
        Resize+=delegate{hidden=WindowState==FormWindowState.Minimized;Invalidate();};
        FormClosed+=delegate{if(frame!=null)frame.Dispose();label.Dispose();detail.Dispose();icon.Dispose();};
    }
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {
        get {CreateParams p=base.CreateParams;p.ExStyle|=NoActivate;return p;}
    }
    protected override void WndProc(ref Message m)
    {
        if(m.Msg==MouseActivate){m.Result=new IntPtr(NoActivateResult);return;}
        if(m.Msg==HitTest){
            Point pt=PointToClient(Cursor.Position);
            if(pt.Y<Header && pt.X<ClientSize.Width-152){m.Result=new IntPtr(Caption);return;}
            if(pt.X>=Width-16 && pt.Y>=Height-16){m.Result=new IntPtr(BottomRight);return;}
        }
        base.WndProc(ref m);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if(e.Button!=MouseButtons.Left || e.Y>=Header)return;
        int fromRight=Width-e.X;
        if(fromRight<=38)Close();
        else if(fromRight<=76)WindowState=FormWindowState.Minimized;
        else if(fromRight<=114) {paused=!paused;Invalidate();}
        else if(fromRight<=152) {TopMost=!TopMost;Invalidate();}
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g=e.Graphics;
        bool live=notice==null && !paused;
        g.FillEllipse(live?Brushes.MediumSpringGreen:Brushes.Goldenrod,14,15,8,8);
        g.DrawString("SwiftDesk",label,Brushes.White,30,10);
        g.DrawString("桌面 "+child+"  ·  "+(paused?"已暂停":live?"只读预览":"等待连接"),detail,Brushes.LightGray,112,10);
        if(Width>490)g.DrawString("#"+frames,detail,Brushes.LightSlateGray,Width-225,10);
        g.DrawString(TopMost?"置顶":"浮动",detail,TopMost?Brushes.Turquoise:Brushes.LightGray,Width-149,10);
        g.DrawString(paused?"▶":"Ⅱ",icon,Brushes.White,Width-105,7);
        g.DrawString("−",icon,Brushes.White,Width-64,7);
        g.DrawString("×",icon,Brushes.White,Width-27,7);
        if(frame!=null){
            float ratio=Math.Min((Width-2f)/frame.Width,(Height-Header-2f)/frame.Height);
            int w=(int)(frame.Width*ratio),h=(int)(frame.Height*ratio);
            g.DrawImage(frame,(Width-w)/2,Header+(Height-Header-h)/2,w,h);
        }
        if(notice!=null)g.DrawString(notice,detail,Brushes.White,16,Header+12);
        g.DrawLine(Pens.LightSlateGray,Width-11,Height-3,Width-3,Height-11);
    }
    void Watch()
    {
        try {
            using(NamedPipeClientStream input=new NamedPipeClientStream(".",Channel(parent,child),PipeDirection.InOut,
                PipeOptions.None,TokenImpersonationLevel.Identification)){
                input.Connect(14000);
                if(!Peer(input,false,child))throw new IOException();
                BinaryReader reader=new BinaryReader(input);
                while(!IsDisposed){
                    if(!paused && !hidden){
                        input.WriteByte(1);
                        int n=reader.ReadInt32();
                        if(n<=0||n>MaxFrame)throw new IOException();
                        using(MemoryStream stream=new MemoryStream(reader.ReadBytes(n)))
                        using(Image next=Image.FromStream(stream)){
                            Invoke(new Action(delegate{
                                if(frame!=null)frame.Dispose();
                                frame=new Bitmap(next);
                                frames++;notice=null;Invalidate();
                            }));
                        }
                    }
                    Thread.Sleep(FrameMs);
                }
            }
        }catch(Exception){
            if(IsHandleCreated && !IsDisposed)BeginInvoke(new Action(delegate{
                if(frame!=null){frame.Dispose();frame=null;}
                notice="画面连接中断，请关闭预览后重新打开。";Invalidate();
            }));
        }
    }
    [STAThread] static void Main(string[] args)
    {
        int parent,child;
        if(args.Length!=3||!Int32.TryParse(args[1],out parent)||!Int32.TryParse(args[2],out child)||child<=0||parent==child)return;
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        int current=Process.GetCurrentProcess().SessionId;
        if(args[0]=="source" && current==child){
            try {StreamDesktop(parent,child);}catch(IOException){}catch(System.ComponentModel.Win32Exception){}
        }else if(args[0]=="view" && current==parent) {
            uint id;
            if(!WTSGetChildSessionId(out id)||id!=child)return;
            Application.EnableVisualStyles();
            Application.Run(new DeskPreview(parent,child));
        }
    }
}
