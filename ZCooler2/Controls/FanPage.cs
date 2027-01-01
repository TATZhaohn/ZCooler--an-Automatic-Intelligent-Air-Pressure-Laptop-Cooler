using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Shapes;

namespace ZCooler;

public partial class FanPage : UserControl
{
    readonly Hub hub;
    Profile draft = new();
    readonly Slider speed = new() { Maximum = 200, TickFrequency = 1, IsSnapToTickEnabled = true, Margin = new Thickness(0,10,0,4) };
    readonly TextBlock target = new(), caption = new(), note = new();
    readonly ComboBox strategy=new(){Width=190,ItemsSource=new[]{"经典温控","智能预测 · 保守","智能预测 · 均衡","智能预测 · 积极"}};
    readonly DockPanel policy=new(){Margin=new Thickness(0,0,0,6)};
    readonly Canvas plot = new() { Height = 206, Background = Brushes.Transparent };
    readonly TextBox[] boxes = new TextBox[8];
    readonly Button[] modes = new Button[5];
    double? temp;
    bool updating;
    int drag = -1;
    public FanPage(Hub hub)
    {
        this.hub = hub;
        var root = new StackPanel(); Content = root;
        StackPanel Card(string title,Panel actions)
        {
            var panel = new StackPanel();
            var border = new Border { Child = panel };
            border.SetResourceReference(StyleProperty,"PanelCard"); root.Children.Add(border);
            var header = new DockPanel();panel.Children.Add(header);
            DockPanel.SetDock(actions,Dock.Right);header.Children.Add(actions);
            var heading = new TextBlock { Text = title, VerticalAlignment=VerticalAlignment.Center };
            heading.SetResourceReference(StyleProperty,"Heading"); header.Children.Add(heading); return panel;
        }
        Button Btn(Panel panel, string text, Action action)
        {
            var b = new Button { Content = text, Margin = new Thickness(0,3,7,3) };
            b.Click += (_,_) => action(); panel.Children.Add(b); return b;
        }
        var buttons=new StackPanel { Orientation=Orientation.Horizontal };
        Btn(buttons,"撤销",Reload).Margin=new Thickness(0,0,8,0);
        var apply=Btn(buttons,"应用风扇",Apply);apply.Margin=new Thickness(0);apply.SetResourceReference(StyleProperty,"Primary");
        var top = Card("风扇模式",buttons);
        var row = new UniformGrid { Rows = 1, Margin=new Thickness(-4,16,-4,12) }; top.Children.Add(row);
        string[] labels = ["自动", "安静", "性能", "狂暴", "关闭"];
        for(int i=0;i<5;i++) { int m=i; modes[i]=Btn(row, labels[i], () => { draft.Fan=m; Render(); }); modes[i].Margin=new Thickness(4,0,4,0); }
        DockPanel.SetDock(strategy,Dock.Right);policy.Children.Add(strategy);
        policy.Children.Add(new TextBlock{Text="温控策略",VerticalAlignment=VerticalAlignment.Center});top.Children.Add(policy);
        strategy.SelectionChanged+=(_,_)=>{if(!updating){draft.Prediction=strategy.SelectedIndex;Render();}};
        top.Children.Add(speed);
        speed.ValueChanged += (_,_) => { if(!updating) { draft.Speed = (int)speed.Value; Render(); } };
        top.Children.Add(caption); target.Margin = new Thickness(0,8,0,0); target.SetResourceReference(ForegroundProperty,"Accent"); top.Children.Add(target);
        var presets=new WrapPanel();
        var graph=Card("自动模式 · 八档 PWM 曲线",presets);
        ((Border)graph.Parent).Margin=new Thickness(0,14,0,0);
        Btn(presets,"静音",()=>Preset([5,10,15,20,25,40,65,90]));
        Btn(presets,"均衡",()=>Preset([10,15,20,25,30,50,80,90]));
        Btn(presets,"性能",()=>Preset([20,30,40,55,70,85,95,100]));
        Btn(presets,"恢复默认",()=>Preset(new Profile().Curve));
        graph.Children.Add(plot);
        plot.SizeChanged += (_,_)=>Draw();
        plot.MouseLeftButtonDown += (_,e)=> { var pt=e.GetPosition(plot); if(plot.ActualWidth<100)return; drag=Math.Clamp((int)Math.Round((pt.X-LeftEdge)/Gap),0,7); plot.CaptureMouse(); Move(pt); };
        plot.MouseMove += (_,e)=> { if(drag>=0 && plot.IsMouseCaptured) Move(e.GetPosition(plot)); };
        plot.MouseLeftButtonUp += (_,_)=>plot.ReleaseMouseCapture();
        plot.LostMouseCapture += (_,_)=>drag=-1;
        var inputs=new UniformGrid { Rows=1, Margin = new Thickness(36,0,0,0) }; graph.Children.Add(inputs);
        for(int i=0;i<8;i++)
        {
            int k=i; var box=boxes[i]=new TextBox { TextAlignment=TextAlignment.Center, Margin=new Thickness(3), MaxLength=3, ToolTip=$"{55+5*i} °C 档 · PWM 0–100%" };
            box.TextChanged += (_,_)=> { if(!updating && int.TryParse(box.Text,out int value) && value is >=0 and <=100) { draft.Curve[k]=value; Render(); } };
            inputs.Children.Add(box);
        }
        note.Margin=new Thickness(0,10,0,0); note.TextWrapping=TextWrapping.Wrap; note.SetResourceReference(ForegroundProperty,"Muted"); graph.Children.Add(note);
        Reload();
    }
    const double LeftEdge=36;
    double Gap => (plot.ActualWidth-LeftEdge)/8;
    void Move(Point p)
    {
        draft.Curve[drag]=Math.Clamp((int)Math.Round((172-p.Y)/1.5),0,100);
        updating=true; boxes[drag].Text=draft.Curve[drag].ToString(); updating=false; Render();
    }
    void Preset(int[] values)
    {
        draft.Curve=values; updating=true;
        for(int i=0;i<8;i++) boxes[i].Text=values[i].ToString();
        updating=false; Render();
    }
    public void Reload()
    {
        draft=hub.Current.Copy(); updating=true; strategy.SelectedIndex=draft.Prediction;speed.Value=draft.Speed; updating=false; Preset(draft.Curve);
    }
    void Apply()
    {
        foreach(var b in boxes) if(!int.TryParse(b.Text,out int v) || v is <0 or >100) { hub.Notify("每档 PWM 请输入 0 至 100 的整数"); b.Focus(); return; }
        var p=hub.Current.Copy(); p.Fan=draft.Fan;p.Prediction=draft.Prediction; p.Speed=draft.Speed; p.Curve=(int[])draft.Curve.Clone(); hub.Apply(p);
    }
    public void Tick(double? temperature)
    {
        temp=temperature is double t && double.IsFinite(t) && t>=0 ? t : null;
        if(IsVisible) UpdateTarget();
    }
    void Render()
    {
        for(int i=0;i<5;i++) if(draft.Fan==i) modes[i].SetResourceReference(StyleProperty,"Primary"); else modes[i].ClearValue(StyleProperty);
        speed.IsEnabled=draft.Fan is >=1 and <=3;
        policy.Visibility=draft.Fan==0?Visibility.Visible:Visibility.Collapsed;
        speed.Visibility=speed.IsEnabled?Visibility.Visible:Visibility.Collapsed;
        caption.Text=speed.IsEnabled ? $"转速倍率   {draft.Speed}%     ·     0–200% 是模式倍率，并非实际转速" : draft.Fan==0 ? "根据 CPU 与 GPU 的最高有效温度自动分档" : "风扇关闭，灯光仍可独立设置";
        note.Text=Enumerable.Range(1,7).Any(i=>draft.Curve[i]<draft.Curve[i-1]) ? "注意：曲线包含升温降速的档位，请确认高温散热能力。" : "拖动图表或输入 0–100% 自定义每档 PWM。低于 55°C 使用首档，90°C 以上使用末档。点击应用后生效。";
        if(draft.Fan==0 && draft.Prediction>0)caption.Text=Forecast.Eligible(draft)?"结合升温趋势、持续功耗增量与目标 PWM 提前加速。温度灯效也会提前变化。":"曲线包含升温降速档位，自动回退至经典温控。";
        UpdateTarget();
    }
    void UpdateTarget()
    {
        string pwm=draft.Fan==0 && temp==null && hub.Config.Power ? "—" : Protocol.Pwm(draft,hub.Config.Power,temp??0)+"%";
        target.Text=$"目标 PWM 预览   {pwm}      ·      控制温度   {temp?.ToString("F1")??"—"} °C" + (hub.Config.Power?"":"      ·      总开关已关闭"); Draw();
    }
    void Draw()
    {
        plot.Children.Clear(); if(Gap<10)return;
        void Put(FrameworkElement el,double x,double y) { Canvas.SetLeft(el,x); Canvas.SetTop(el,y); plot.Children.Add(el); }
        void Label(string text,double x,double y,string color="Muted") { var tb=new TextBlock { Text=text, FontSize=12 }; tb.SetResourceReference(ForegroundProperty,color); Put(tb,x,y); }
        void Bar(double x,double y,double w,double h,string color,double opacity=1) { var r=new Rectangle { Width=w,Height=h,Opacity=opacity }; r.SetResourceReference(Shape.FillProperty,color); Put(r,x,y); }
        int active=temp is double t && draft.Fan==0 && hub.Config.Power ? Protocol.Index(t) : -1;
        if(active>=0)Bar(LeftEdge+active*Gap,20,Gap,153,"Accent",0.12);
        for(int v=0;v<=100;v+=25) { double y=172-v*1.5; Label(v+"%",0,y-9); Bar(LeftEdge,y,8*Gap,1,"BorderColor"); }
        if(temp is double c) Bar(LeftEdge+Math.Clamp((c-55)/5,0,7.97)*Gap,15,1.5,161,"Text",0.65);
        double prev=172;
        for(int i=0;i<8;i++)
        {
            double x=LeftEdge+i*Gap,y=172-draft.Curve[i]*1.5;
            Bar(x,y,Gap,172-y,"Accent",0.07); Bar(x,y-1,Gap,2,"Accent");
            if(i>0) Bar(x-1,Math.Min(prev,y),2,Math.Abs(prev-y),"Accent"); prev=y;
            var dot=new Ellipse { Width=11,Height=11,Cursor=System.Windows.Input.Cursors.SizeNS }; dot.SetResourceReference(Shape.FillProperty,"Accent"); Put(dot,x-5.5,y-5.5);
            Label($"{55+i*5}°C",x+Gap/2-15,180,i==active?"Accent":"Muted");
        }
    }
}
