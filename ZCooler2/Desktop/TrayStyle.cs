using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
namespace ZCooler;

internal sealed class TrayStyle(bool dark) : ToolStripProfessionalRenderer
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(System.IntPtr hwnd,int attribute,ref int value,int size);

    private static void ConfigureCorners(object? sender,System.EventArgs args)
    {
        if(sender is not ToolStrip strip || !strip.IsHandleCreated)return;
        strip.SizeChanged-=ResizeCorners;
        strip.Region=null;
        // Win11 由合成器绘制圆角，避免整数像素窗口区域产生阶梯边缘。
        int round=2; // DWMWCP_ROUND
        if(System.OperatingSystem.IsWindowsVersionAtLeast(10,0,22000) &&
           DwmSetWindowAttribute(strip.Handle,33,ref round,sizeof(int))==0)return;
        strip.SizeChanged+=ResizeCorners;
        ResizeCorners(strip,args);
    }
    private Color Pick(int light,int night)=>Color.FromArgb((dark?night:light)|unchecked((int)0xff000000));
    private Color Accent=>Pick(0x185BCD,0x78B6FF);
    private Color Line=>Pick(0xD7E1EA,0x2B384C);
    public void Apply(ToolStrip strip)
    {
        RoundedEdges=false;
        strip.HandleCreated-=ConfigureCorners;
        strip.HandleCreated+=ConfigureCorners;
        if(strip.IsHandleCreated)ConfigureCorners(strip,System.EventArgs.Empty);
        strip.Renderer=this;strip.BackColor=Pick(0xffffff,0x151C28);
        foreach(ToolStripItem item in strip.Items)
        {
            item.ForeColor=item.Tag is "connect" ? Pick(0xffffff,0x0D1119) : item is ToolStripLabel ? Pick(0x53687C,0xA6B5CB) : Pick(0x122439,0xF1F5FF);
            if(item is ToolStripMenuItem m)
            {
                m.Padding=new Padding(2,4,4,4);
                if(m.HasDropDownItems)Apply(m.DropDown);
            }
        }
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)=>e.Graphics.Clear(e.ToolStrip.BackColor);
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e){}
    private static GraphicsPath Outline(ToolStrip strip,float inset)
    {
        var path=new GraphicsPath();
        float d=System.MathF.Min(16f*strip.DeviceDpi/96f,System.Math.Min(strip.Width,strip.Height))-2*inset;
        float x=strip.Width-inset-d,y=strip.Height-inset-d;
        path.AddArc(inset,inset,d,d,180,90);path.AddArc(x,inset,d,d,270,90);
        path.AddArc(x,y,d,d,0,90);path.AddArc(inset,y,d,d,90,90);
        path.CloseFigure();return path;
    }
    private static void ResizeCorners(object? sender,System.EventArgs args)
    {
        if(sender is not ToolStrip strip || strip.IsDisposed || strip.Width<20 || strip.Height<20)return;
        using var path=Outline(strip,0);
        strip.Region=new Region(path);
    }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    {
        using var p=new Pen(Line);
        using var path=Outline(e.ToolStrip,.5f);
        e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
        e.Graphics.DrawPath(p,path);
    }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        bool join=e.Item.Tag is "connect";
        if(!join&&!e.Item.Selected)return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        using var brush=new SolidBrush(join?(e.Item.Selected?Pick(0x124AA9,0xA0CDFF):Accent):Pick(0xE6EFFD,0x222E40));
        using var path=new GraphicsPath();int r=System.Math.Min(e.Item.Width,(e.ToolStrip?.Width??e.Item.Width)-e.Item.Bounds.Left)-18,b=e.Item.Height-14;
        path.AddArc(6,2,12,12,180,90);path.AddArc(r,2,12,12,270,90);path.AddArc(r,b,12,12,0,90);path.AddArc(6,b,12,12,90,90);path.CloseFigure();g.FillPath(brush,path);
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        var bounds=e.TextRectangle;
        if(e.Item is ToolStripLabel) bounds.Width=TextRenderer.MeasureText(e.Graphics,e.Text,e.TextFont).Width+4;
        bounds.Y=0;
        bounds.Height=e.Item.Height;
        TextRenderer.DrawText(e.Graphics,e.Text,e.TextFont,bounds,e.Item.ForeColor,
            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
    }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e){e.ArrowColor=Accent;base.OnRenderArrow(e);}
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        using var brush=new SolidBrush(Accent);e.Graphics.FillEllipse(brush,12,e.Item.Height/2-4,8,8);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    {
        using var p=new Pen(Line);e.Graphics.DrawLine(p,12,3,e.Item.Width-12,3);
    }
}
