using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.IO;

internal sealed class PetArt : IDisposable
{
    internal const int Side = 144;
    const int Canvas = 1254;
    // 原图只读。每格先隔开手写标题，再按绘制区域对齐脚底。
    static readonly Rectangle[] Cells = {
        new Rectangle(74,110,298,244), new Rectangle(484,123,248,231), new Rectangle(830,40,341,314),
        new Rectangle(60,517,270,231), new Rectangle(459,535,296,213), new Rectangle(878,502,306,246),
        new Rectangle(88,899,229,252), new Rectangle(438,892,320,259), new Rectangle(870,912,332,239)
    };
    static readonly Rectangle[] Symbols = {
        new Rectangle(222,116,115,73), Rectangle.Empty, new Rectangle(831,41,67,57),
        Rectangle.Empty, new Rectangle(676,624,76,110), new Rectangle(1104,526,76,125),
        new Rectangle(161,1056,54,54), new Rectangle(668,907,87,80), new Rectangle(1140,915,57,128)
    };
    // 只让与外部连通的白底穿透，保留线稿内部的白色。每张图加载时处理一次。
    sealed class Background
    {
        const int Width = Canvas/2;
        readonly int[] pixels = new int[Width*Width];
        readonly int[] queue = new int[Width*Width];
        int tail;

        void Visit(int at)
        {
            int pixel = pixels[at];
            if (pixel == 0) return;
            int r = (pixel>>16)&255, g = (pixel>>8)&255, b = pixel&255;
            if (Math.Min(r,Math.Min(g,b)) < 166 || Math.Max(r,Math.Max(g,b))-Math.Min(r,Math.Min(g,b)) > 50) return;
            pixels[at] = 0;
            queue[tail++] = at;
        }
        internal Bitmap Load(string name)
        {
            Bitmap result;
            using (Stream stream = typeof(PetArt).Assembly.GetManifestResourceStream("SwiftDesk."+name+".png"))
            using (Bitmap full = new Bitmap(stream))
                result = new Bitmap(full,Width,Width);
            BitmapData data = result.LockBits(new Rectangle(0,0,Width,Width),ImageLockMode.ReadWrite,PixelFormat.Format32bppArgb);
            Marshal.Copy(data.Scan0,pixels,0,pixels.Length);
            tail = 0;
            Visit(0);
            for (int i = 0; i < tail; i++)
            {
                int p = queue[i];
                if (p >= Width) Visit(p-Width);
                if (p < pixels.Length-Width) Visit(p+Width);
                if (p%Width != 0) Visit(p-1);
                if ((p+1)%Width != 0) Visit(p+1);
            }
            Marshal.Copy(pixels,0,data.Scan0,pixels.Length);
            result.UnlockBits(data);
            return result;
        }
    }
    readonly Bitmap sheet, ready, props;
    internal PetArt()
    {
        Background mask = new Background();
        sheet = mask.Load("Otter");
        ready = mask.Load("Ready");
        props = mask.Load("Props");
    }
    public void Dispose() { sheet.Dispose(); ready.Dispose(); props.Dispose(); }

    internal Bitmap Render(int side, PetMotion motion, long now)
    {
        Bitmap output = new Bitmap(side,side,PixelFormat.Format32bppPArgb);
        using (Graphics g = Graphics.FromImage(output))
        {
            g.ScaleTransform(side/(float)Side,side/(float)Side);
            g.TranslateTransform(0,15);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (Brush shadow = new SolidBrush(Color.FromArgb(24,33,29,43)))
            {
                g.FillEllipse(shadow,33,97,78,6);
                g.FillEllipse(shadow,42,98,60,4);
            }
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            if (motion.Drawing == Drawing.State) DrawPose(g,motion.Pose,(int)(now-motion.Started));
            else DrawBridge(g,motion);
        }
        return output;
    }

    // 侧边道具占用空间时，分两帧移动重心，避免人物在最后一帧突然横移。
    static readonly int[] CentersReady = {209,610,1017,204,629,1020,203,618,1026};
    static readonly int[] CentersProps = {224,615,1006,204,634,1029,208,632,1041};
    static readonly int[] Footline = {348,348,348,740,738,739,1142,1134,1133};
    static readonly int[] PropFeet = {391,391,392,767,768,769,1173,1173,1172};
    static readonly int[] Feet = {395,773,1175};
    static void DrawBridgeImage(Graphics g, Bitmap image, int index, int center, float lift)
    {
        const float scale = .264f;
        int x = index%3*418+30, y = Feet[index/3]-330;
        RectangleF rect = new RectangleF(Side/2f+(x-center)*scale,100-(330-lift)*scale,358*scale,334*scale);
        g.DrawImage(image,rect,new RectangleF(x/2f,y/2f,179,167),GraphicsUnit.Pixel);
    }

    void DrawBridge(Graphics g, PetMotion motion)
    {
        int i = (int)motion.Pose;
        switch (motion.Drawing)
        {
            case Drawing.Blink: DrawBridgeImage(g,ready,4,614,2); break;
            case Drawing.Ready: DrawBridgeImage(g,ready,i,CentersReady[i],1); break;
            case Drawing.Prop: DrawBridgeImage(g,props,i,CentersProps[i],Feet[i/3]-PropFeet[i]); break;
        }
    }

    void DrawPose(Graphics g, Pose pose, int ms)
    {
        int index = (int)pose;
        Rectangle cell = Cells[index], symbol = Symbols[index];
        float scale = Math.Min(.342f,Math.Min(110f/cell.Width,92f/cell.Height));
        float wave = (float)Math.Sin(ms*Math.PI/600);
        float tap = (float)Math.Sin(ms*Math.PI/200);
        float dy=0, sx=0, sy=0, turn=0;
        bool show = true;
        switch (pose)
        {
            case Pose.Idle: sy=-3*(float)Math.Sin(ms*Math.PI/1600); break;
            case Pose.Locate:  break;
            case Pose.Click: show=ms%840<340; sx=-Math.Abs(tap); sy=sx; break;
            case Pose.Type: break;
            case Pose.Wait: turn=180*Math.Min(1,Math.Max(0,(ms%1600-1150)/400f)); break;
            case Pose.Confirm: sy=wave*4; break;
            case Pose.Pause: sy=wave; break;
            case Pose.Done: // 庆祝时按抛物线跳起再小幅回弹，落地后只动对勾。
                float t = ms < 420 ? ms/420f : Math.Min(1,(ms-420)/155f);
                dy = -(ms < 420 ? 34 : 5)*t*(1-t);
                sy=-2*wave;
                break;
            case Pose.Error: sx=ms%1500<600 ? 3*tap : 0; break;
        }
        GraphicsState saved = g.Save();
        g.TranslateTransform((Side-cell.Width*scale)/2,100-(Footline[index]-cell.Y)*scale+dy);
        g.ScaleTransform(scale,scale);
        g.TranslateTransform(-cell.X,-cell.Y);
        float ratio = sheet.Width/(float)Canvas;
        g.DrawImage(sheet,cell,cell.X*ratio,cell.Y*ratio,cell.Width*ratio,cell.Height*ratio,GraphicsUnit.Pixel);
        if (pose == Pose.Locate)
            g.FillEllipse(Brushes.White,648+wave*6,205,10,10);
        if (pose == Pose.Type)
        {
            using (Brush key = new SolidBrush(Color.RoyalBlue))
                g.FillEllipse(key,tap < 0 ? 151 : 210,715,13,10);
        }
        if (!symbol.IsEmpty)
        {
            g.CompositingMode = CompositingMode.SourceCopy;
            g.FillRectangle(Brushes.Transparent,symbol);
            g.CompositingMode = CompositingMode.SourceOver;
            if (show)
            {
                float x = symbol.X + symbol.Width/2f, y = symbol.Y + symbol.Height/2f;
                g.TranslateTransform(x+sx/scale,y+sy/scale);
                g.RotateTransform(turn);
                g.TranslateTransform(-x,-y);
                g.DrawImage(sheet,symbol,symbol.X*ratio,symbol.Y*ratio,symbol.Width*ratio,symbol.Height*ratio,GraphicsUnit.Pixel);
            }
        }
        g.Restore(saved);
    }
}
