using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

internal sealed class InputProbe : Form
{
    const int WidthPx=440,HeightPx=245,MaxMinutes=6;
    readonly string lane;
    readonly StreamWriter log;
    readonly Stopwatch time=Stopwatch.StartNew();
    readonly Timer watch=new Timer { Interval=16 };
    int clicks,keys,other;
    Point last;
    bool recording;
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);

    InputProbe(string name,string file)
    {
        lane=name;
        log=new StreamWriter(file,false,new UTF8Encoding(false)) {AutoFlush=true};
        Text="SwiftDesk Input Probe | "+name;
        TopMost=true;
        BackColor=Color.FromArgb(17,38,54);
        ForeColor=Color.White;
        DoubleBuffered=true;
        ClientSize=new Size(WidthPx,HeightPx);
        AutoScaleMode=AutoScaleMode.None;
        FormBorderStyle=FormBorderStyle.FixedToolWindow;
        StartPosition=FormStartPosition.Manual;
        Rectangle screen=Screen.PrimaryScreen.WorkingArea;
        Location=new Point(name=="main"?50:Math.Max(300,screen.Right-WidthPx-65),110);
        Shown+=delegate {
            Activate();
            SetForegroundWindow(Handle);
            Write("start",Process.GetCurrentProcess().SessionId.ToString());
            watch.Start();
        };
        watch.Tick+=delegate {
            if(time.Elapsed.TotalMinutes>MaxMinutes) {Close();return;}
            if(!recording)return;
            Point pt=Cursor.Position;
            if(last!=pt){Write("cursor",pt.X+","+pt.Y);last=pt;}
        };
        Deactivate+=delegate { if(recording) Write("blur",""); };
        Activated+=delegate { Write("focus",""); };
        FormClosed+=delegate {watch.Stop();log.Dispose();};
    }
    void Write(string kind,string value)
    {
        log.WriteLine(Stopwatch.GetTimestamp()+"|"+kind+"|"+value);
    }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        recording=true;
        Point p=PointToScreen(e.Location);
        Write("click",p.X+","+p.Y);
        clicks++;
        Invalidate();
    }
    protected override void OnKeyPress(KeyPressEventArgs e)
    {
        base.OnKeyPress(e);
        if(!recording || GetForegroundWindow()!=Handle)return;
        // 只记录预定测试字符，其他按键只计数，不保存原文。
        if ("mn78".IndexOf(e.KeyChar)>=0){Write("key",e.KeyChar.ToString());keys++;}
        else {Write("other","");other++;}
        Invalidate();
    }
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using(Font title=new Font("Microsoft YaHei UI",14,FontStyle.Bold))
        using(Font detail=new Font("Microsoft YaHei UI",10))
        using(Brush bg=new SolidBrush(lane=="main"?Color.FromArgb(19,110,104):Color.FromArgb(43,88,160))){
            Graphics g=e.Graphics;
            g.DrawString(lane=="main"?"主桌面  ·  输入验证":"子会话  ·  输入验证",title,Brushes.White,20,16);
            g.DrawString("仅接收本窗口测试事件，按 Esc 可中止当前批次。",detail,Brushes.LightGray,20,55);
            for(int i=0;i<2;i++){
                g.FillRectangle(bg,20+i*206,92,191,76);
                g.DrawString(i==0?"A":"B",title,Brushes.White,102+i*206,116);
            }
            g.DrawString("点击 "+clicks+"     测试字符 "+keys+"     其他 "+other,detail,Brushes.White,20,193);
        }
    }
    [STAThread] static void Main(string[] args)
    {
        if(args.Length!=3 || (args[0]!="main" && args[0]!="child") || Process.GetCurrentProcess().SessionId.ToString()!=args[1])return;
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        Application.EnableVisualStyles();
        Application.Run(new InputProbe(args[0],args[2]));
    }
}
