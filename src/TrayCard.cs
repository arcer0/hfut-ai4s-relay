using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

internal sealed class TrayCard : Control {
    static readonly Color Navy=Color.FromArgb(24,47,72);
    readonly Font titleFont=new Font("Microsoft YaHei UI",11,FontStyle.Bold);
    readonly Font clockFont=new Font("Segoe UI",32,FontStyle.Regular);
    readonly Font smallFont=new Font("Microsoft YaHei UI",9,FontStyle.Regular);
    string time="",state="正在连接",detail="等待检测";
    Color dot=Color.Orange;
    readonly bool border;
    public TrayCard(bool border){
        this.border=border;
        SetStyle(ControlStyles.OptimizedDoubleBuffer|ControlStyles.AllPaintingInWmPaint|ControlStyles.UserPaint,true);
        Size=new Size(300,154);BackColor=Color.White;TabStop=false;
        AccessibleName="AI4S平台服务中转";AccessibleRole=AccessibleRole.StaticText;
    }
    public void RefreshTime(){
        string now=DateTime.Now.ToString("HH:mm:ss");
        if(now==time)return;
        time=now;Invalidate(new Rectangle(1,40,Width-2,59));
    }
    public void SetState(Color color,string line,string info){
        dot=color;state=line;detail=info;
        AccessibleDescription=line+" "+info;
        RefreshTime();Invalidate();
    }
    static void DrawTextLine(Graphics g,string value,Font font,Color color,Rectangle box){
        TextRenderer.DrawText(g,value,font,box,color,TextFormatFlags.HorizontalCenter|
            TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding);
    }
    protected override void OnPaint(PaintEventArgs e){
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        if(border)g.DrawRectangle(Pens.LightSteelBlue,0,0,Width-1,Height-1);
        int left=(Width-TextRenderer.MeasureText(g,"AI4S平台服务中转",titleFont,Size.Empty,TextFormatFlags.NoPadding).Width-20)/2;
        using(var halo=new SolidBrush(Color.FromArgb(30,dot)))g.FillEllipse(halo,left-3,17,16,16);
        using(var fill=new SolidBrush(dot))g.FillEllipse(fill,left,20,10,10);
        DrawTextLine(g,"AI4S平台服务中转",titleFont,Navy,new Rectangle(20,10,Width-20,30));
        DrawTextLine(g,time,clockFont,Navy,new Rectangle(0,40,Width,59));
        DrawTextLine(g,state,smallFont,Navy,new Rectangle(4,100,Width-8,22));
        DrawTextLine(g,detail,smallFont,Color.FromArgb(82,105,127),new Rectangle(4,122,Width-8,20));
    }
    protected override void Dispose(bool disposing){
        if(disposing){titleFont.Dispose();clockFont.Dispose();smallFont.Dispose();}
        base.Dispose(disposing);
    }
}

internal sealed class HoverWindow : Form {
    public readonly TrayCard Card=new TrayCard(true);
    readonly Timer timer=new Timer{Interval=100};
    Rectangle anchor;
    public HoverWindow(){
        ShowInTaskbar=false;FormBorderStyle=FormBorderStyle.None;TopMost=true;
        StartPosition=FormStartPosition.Manual;AutoScaleMode=AutoScaleMode.None;
        ClientSize=Card.Size;Controls.Add(Card);
        timer.Tick+=delegate{
            if(!anchor.Contains(Cursor.Position)){Dismiss();return;}
            Card.RefreshTime();
        };
    }
    protected override bool ShowWithoutActivation{get{return true;}}
    protected override CreateParams CreateParams{
        get{var p=base.CreateParams;p.ExStyle|=0x08000000|0x80;p.ClassStyle|=0x20000;return p;}
    }
    public void Reveal(){
        if(Visible)return;
        var point=Cursor.Position;
        var bounds=Screen.FromPoint(point).WorkingArea;
        int x=Math.Max(bounds.Left+4,Math.Min(point.X-Width/2,bounds.Right-Width-4));
        int y=point.Y-Height-22;
        if(y<bounds.Top)y=point.Y+24;
        Location=new Point(x,Math.Min(y,bounds.Bottom-Height-4));
        anchor=new Rectangle(point.X-17,point.Y-17,35,35);
        Card.RefreshTime();Show();timer.Start();
    }
    public void Dismiss(){timer.Stop();Hide();}
    protected override void Dispose(bool disposing){
        if(disposing)timer.Dispose();
        base.Dispose(disposing);
    }
}
