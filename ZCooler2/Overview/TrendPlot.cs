using System;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace ZCooler;

// 每条线一个冻结的 Geometry，鼠标悬停时直接复用，不为每个采样点创建控件。
public sealed class TrendPlot : FrameworkElement
{
    static readonly Pen CpuLine = MakePen(69,143,248);
    static readonly Pen GpuLine = MakePen(233,140,65);
    static Pen MakePen(byte r, byte g, byte b)
    {
        var pen=new Pen(new SolidColorBrush(Color.FromRgb(r,g,b)),1.8) { LineJoin=PenLineJoin.Round };
        pen.Freeze();
        return pen;
    }
    Sample[] samples=[];
    DateTime start,end;
    bool power;
    double ceiling=100;
    Geometry? cpu,gpu;
    Point? cursor;
    const double Left=42, Top=12;
    double WidthPx => ActualWidth-Left-26;
    double HeightPx => ActualHeight-Top-28;
    internal Action<string>? HoverChanged { get; set; }
    internal TrendPlot? Peer {get;set;}
    internal static double? Value(Sample s, bool isCpu, bool watts)
    {
        double? n=watts ? (isCpu ? s.CpuW : s.GpuW) : (isCpu ? s.Cpu : s.Gpu);
        return n.HasValue && double.IsFinite(n.Value) ? n : null;
    }

    internal void Update(Sample[] data,DateTime from,DateTime until,bool watts)
    {
        samples=data; start=from; end=until; power=watts;
        double maximum=power ? 20 : 100;
        foreach (var s in samples)
            maximum=Math.Max(maximum,Math.Max(Value(s,true,power)??0,Value(s,false,power)??0));
        ceiling=Math.Ceiling(maximum/20)*20;
        cpu=gpu=null;
        UpdateHover();
        InvalidateVisual();
    }

    double X(DateTime time) => Left+(time-start).TotalSeconds/(end-start).TotalSeconds*WidthPx;
    double Y(double value) => Top+HeightPx*(1-Math.Clamp(value/ceiling,0,1));
    StreamGeometry BuildLine(bool isCpu)
    {
        var line=new StreamGeometry();
        using (var draw=line.Open())
        {
            DateTime? last=null;
            foreach (var s in samples)
            {
                if (Value(s,isCpu,power) is not double v) { last=null; continue; }
                var point=new Point(X(s.Time),Y(v));
                // 睡眠及传感器丢失不是连续测量，不跨空白连线。
                if (!last.HasValue || !s.ConnectFrom(last.Value))
                    draw.BeginFigure(new Point(point.X-.5,point.Y),false,false);
                draw.LineTo(point,true,true);
                last=s.Time;
            }
        }
        line.Freeze();
        return line;
    }

    int Closest()
    {
        if (cursor is not Point p || WidthPx<=0 || p.X<Left || p.X>Left+WidthPx || samples.Length==0) return -1;
        int a=0,b=samples.Length-1;
        while(a<b)
        {
            int mid=a+(b-a)/2;
            if (X(samples[mid].Time)<p.X) a=mid+1; else b=mid;
        }
        if (a>0 && Math.Abs(X(samples[a-1].Time)-p.X)<Math.Abs(X(samples[a].Time)-p.X)) a--;
        int next=p.X<X(samples[a].Time)?a:a+1;
        if(next>0 && next<samples.Length && samples[next].ConnectFrom(samples[next-1].Time))return a;
        return Math.Abs(X(samples[a].Time)-p.X)<=7 ? a : -1;
    }

    void UpdateHover()
    {
        int index=Closest();
        if (index<0)
        {
            HoverChanged?.Invoke(samples.Length==0 ? "等待采样…" : "移至曲线查看采样值");
            return;
        }
        var s=samples[index];
        string Display(double? v) => v.HasValue ? $"{v:F1} {(power?"W":"°C")}" : "—";
        HoverChanged?.Invoke($"{s.Time:HH:mm:ss}    /    CPU  {Display(Value(s,true,power))}      GPU  {Display(Value(s,false,power))}");
    }

    void Move(Point? point)
    {
        int before=Closest();cursor=point;
        if(before==Closest())return;
        UpdateHover();InvalidateVisual();
    }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        var p=e.GetPosition(this);Move(p);Peer?.Move(p);
    }
    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        Move(null);Peer?.Move(null);
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        cpu=gpu=null;
    }
    protected override void OnRender(DrawingContext dc)
    {
        if (WidthPx<=0 || HeightPx<=0 || start>=end) return;
        dc.DrawRectangle(Brushes.Transparent,null,new Rect(RenderSize));
        var muted=TryFindResource("Muted") as Brush ?? Brushes.Gray;
        var grid=new Pen(TryFindResource("BorderColor") as Brush ?? Brushes.Gray,1);
        var dpi=VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var type=new Typeface("Segoe UI");
        void Label(string text,double x,double y) => dc.DrawText(new FormattedText(text,CultureInfo.CurrentCulture,
            FlowDirection.LeftToRight,type,11,muted,dpi),new Point(x,y));
        for(int i=0;i<=4;i++)
        {
            double y=Top+HeightPx*i/4;
            dc.DrawLine(grid,new Point(Left,y),new Point(Left+WidthPx,y));
            Label($"{ceiling*(4-i)/4:0}"+(i==0?(power?" W":"°C"):""),0,y-8);
            var t=start+(end-start)*(i/4.0);
            Label(t.ToString((end-start).TotalMinutes<=5?"HH:mm:ss":"HH:mm"),X(t)-20,HeightPx+Top+7);
        }
        dc.DrawGeometry(null,CpuLine,cpu??=BuildLine(true));
        dc.DrawGeometry(null,GpuLine,gpu??=BuildLine(false));
        int index=Closest();
        if (index>=0)
        {
            var sample=samples[index];
            double x=X(sample.Time);
            dc.DrawLine(new Pen(muted,1),new Point(x,Top),new Point(x,Top+HeightPx));
            if (Value(sample,true,power) is double c) dc.DrawEllipse(CpuLine.Brush,null,new Point(x,Y(c)),4,4);
            if (Value(sample,false,power) is double g) dc.DrawEllipse(GpuLine.Brush,null,new Point(x,Y(g)),4,4);
        }
    }
}
