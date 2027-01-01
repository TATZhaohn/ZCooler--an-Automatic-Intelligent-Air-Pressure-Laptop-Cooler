using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ZCooler;

public partial class LightPage : UserControl
{
    readonly Hub hub;
    bool changing;
    int mode;
    double saturation, value;
    Color color;
    Window? host;
    bool running;
    void UpdateAnimation(object? sender,EventArgs args)
    {
        bool play=mode is 0 or 1 && IsVisible && host is {WindowState:not WindowState.Minimized} && SystemParameters.ClientAreaAnimation;
        if(play==running)return;
        running=play;
        if(play)CompositionTarget.Rendering+=RenderFrame;
        else CompositionTarget.Rendering-=RenderFrame;
    }
    void RenderFrame(object? sender,EventArgs args)
    {
        double phase=running?Phase:0;
        for(int i=0;i<Strip.Children.Count;i++)
            ((SolidColorBrush)((Border)Strip.Children[i]).Background).Color=Hsv(phase+(mode==1?(Strip.Children.Count-1-i)*15:0),1,1);
    }
    string Code => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
    public LightPage(Hub hub)
    {
        this.hub=hub;
        InitializeComponent();
        for(int i=0;i<24;i++) Strip.Children.Add(new Border { Background=new SolidColorBrush(), Height=18, CornerRadius=new CornerRadius(5),Margin=new Thickness(3,0,3,0) });
        Loaded+=(_,e)=>{host=Window.GetWindow(this);if(host!=null)host.StateChanged+=UpdateAnimation;UpdateAnimation(this,e);};
        Unloaded+=(_,e)=>{if(host!=null)host.StateChanged-=UpdateAnimation;host=null;UpdateAnimation(this,e);};
        IsVisibleChanged+=(_,_)=>UpdateAnimation(this,EventArgs.Empty);
        Populate(Presets,["#FF3159","#FF843C","#FFCD38","#96F538","#27E889","#00DDFF","#458FF8","#725AFF","#B943F7","#FF50D7","#FFFFFF","#000000"]);
        Reload();
    }

    public void Reload()
    {
        mode=hub.Current.Light;
        SetColor(Parse(hub.Current.Color,out var c)?c:Colors.White);
        Populate(Favorites,hub.Config.Favorites);
        Populate(Recent,hub.Config.Recent);
        SelectMode(mode);
    }
    internal static double Phase=>(Environment.TickCount64/30.0)%360;
    internal static Color ThermalColor(double? temperature)=>temperature switch
        {
            null or <=0 => Color.FromRgb(36,44,59),
            <50 => Color.FromRgb(0,100,255), <65 => Color.FromRgb(100,255,0),
            <80 => Color.FromRgb(255,165,0), _ => Colors.Red
        };
    public void Tick(double? temperature)
    {
        Color thermal=ThermalColor(temperature);
        UpdateAnimation(this,EventArgs.Empty);
        if(mode is 0 or 1){if(!running)RenderFrame(this,EventArgs.Empty);}
        else foreach(Border cell in Strip.Children)
            ((SolidColorBrush)cell.Background).Color=mode switch { 2=>thermal, 3=>color, _=>Color.FromRgb(36,44,59) };
        Caption.Text="本地预览  /  "+(mode switch
        {
            0=>"全灯带同步变色", 1=>"彩虹色沿灯带流动", 2=>temperature is >0 ? $"控制温度 {temperature:F1} °C · 50 / 65 / 80 °C 分段" : "等待有效温度",
            3=>"单色常亮  "+Code, _=>"仅关闭灯光，保留风扇设置"
        })+"    ·    点击应用后生效";
    }
    void SelectMode(int index)
    {
        mode=index;
        for(int i=0;i<Options.Children.Count;i++)
        {
            if(i==mode) ((Button)Options.Children[i]).SetResourceReference(StyleProperty,"Primary");
            else Options.Children[i].ClearValue(StyleProperty);
        }
        Tick(hub.Temperature);
    }
    void ChooseMode(object sender,RoutedEventArgs e)
    {
        if(e.OriginalSource is Button b && Options.Children.IndexOf(b)>=0) SelectMode(Options.Children.IndexOf(b));
    }
    internal static bool Parse(string text,out Color c)
    {
        c=Colors.White;
        if(text.StartsWith('#')) text=text[1..];
        if(text.Length!=6 || !uint.TryParse(text,NumberStyles.AllowHexSpecifier,CultureInfo.InvariantCulture,out uint rgb))return false;
        c=Color.FromRgb((byte)(rgb>>16),(byte)(rgb>>8),(byte)rgb); return true;
    }
    internal static Color Hsv(double hue,double s,double v)
    {
        double h=hue%360/60;
        double c=s*v,x=c*(1-Math.Abs(h%2-1)),m=v-c;
        var (r,g,b)=h switch { <1=>(c,x,0d), <2=>(x,c,0d), <3=>(0d,c,x), <4=>(0d,x,c), <5=>(x,0d,c), _=>(c,0d,x) };
        byte Channel(double n)=>(byte)Math.Round(255*(n+m));
        return Color.FromRgb(Channel(r),Channel(g),Channel(b));
    }
    void SetColor(Color c,bool fromPalette=false,bool editingHex=false,bool editingRgb=false)
    {
        changing=true;
        color=c;
        if(!fromPalette)
        {
            double hi=Math.Max(c.R,Math.Max(c.G,c.B)), lo=Math.Min(c.R,Math.Min(c.G,c.B)),d=hi-lo;
            value=hi/255; saturation=hi==0?0:d/hi;
            if(d>0) Hue.Value=((hi==c.R?(c.G-c.B)/d:hi==c.G?2+(c.B-c.R)/d:4+(c.R-c.G)/d)*60+360)%360;
        }
        Palette.Background=new SolidColorBrush(Hsv(Hue.Value,1,1));
        PositionMarker();
        Swatch.Background=new SolidColorBrush(c);
        if(!editingHex) Hex.Text=Code;
        if(!editingRgb) { Red.Text=c.R.ToString(); Green.Text=c.G.ToString(); Blue.Text=c.B.ToString(); }
        changing=false;
        SetValid(true);
        Tick(hub.Temperature);
    }
    void SetValid(bool valid)
    {
        Star.Content=hub.Config.Favorites.Contains(Code)?"取消收藏":"收藏颜色";
        Star.IsEnabled=ApplyButton.IsEnabled=valid;
        Hint.Text=valid?"选择颜色会切换到单色常亮":"请输入六位 HEX 或 0–255 的 RGB";
    }
    void HexChanged(object sender,TextChangedEventArgs e)
    {
        if(changing)return;
        if(!Parse(Hex.Text,out var c)){ SetValid(false);return; }
        SetColor(c,editingHex:true); SelectMode(3);
    }
    void RgbChanged(object sender,TextChangedEventArgs e)
    {
        if(changing)return;
        if(!byte.TryParse(Red.Text,out var r)||!byte.TryParse(Green.Text,out var g)||!byte.TryParse(Blue.Text,out var b)){ SetValid(false);return; }
        SetColor(Color.FromRgb(r,g,b),editingRgb:true); SelectMode(3);
    }
    void PositionMarker()
    {
        Canvas.SetLeft(Marker,Palette.ActualWidth*saturation-7);
        Canvas.SetTop(Marker,Palette.ActualHeight*(1-value)-7);
    }
    void Resize(object sender,SizeChangedEventArgs e)=>PositionMarker();
    void SetFromPalette()
    {
        SetColor(Hsv(Hue.Value,saturation,value),true);
        if(mode!=3)SelectMode(3);
    }
    void HueChanged(object sender,RoutedPropertyChangedEventArgs<double> e){ if(!changing && IsLoaded)SetFromPalette(); }
    void Pick(object sender,MouseButtonEventArgs e){Palette.CaptureMouse(); Drag(sender,e);}
    void Release(object sender,MouseButtonEventArgs e)=>Palette.ReleaseMouseCapture();
    void Drag(object sender,MouseEventArgs e)
    {
        if(!Palette.IsMouseCaptured || e.LeftButton!=MouseButtonState.Pressed)return;
        var p=e.GetPosition(Palette);
        saturation=Math.Clamp(p.X/Palette.ActualWidth,0,1);
        value=1-Math.Clamp(p.Y/Palette.ActualHeight,0,1);
        SetFromPalette();
    }
    void Populate(WrapPanel panel,IEnumerable<string> codes)
    {
        panel.Children.Clear();
        foreach(var item in codes)
        {
            if(!Parse(item,out var c))continue;
            var b=new Button { Width=34,Height=28,MinWidth=0,MinHeight=0,Padding=new Thickness(0),Margin=new Thickness(0,1,8,1),ToolTip=item,
                Content=new Border { Width=24,Height=22,CornerRadius=new CornerRadius(5),Background=new SolidColorBrush(c) } };
            b.Click+=(_,_)=>{SetColor(c); SelectMode(3);};
            panel.Children.Add(b);
        }
        if(panel.Children.Count==0)panel.Children.Add(new TextBlock{Text="暂无颜色",VerticalAlignment=VerticalAlignment.Center,Opacity=.65,Height=26});
    }
    void ToggleFavorite(object sender,RoutedEventArgs e)
    {
        var favorites=hub.Config.Favorites;
        if(!favorites.Remove(Code))
        {
            if(favorites.Count>=24){hub.Notify("已收藏 24 种颜色，请先取消一项收藏");return;}
            favorites.Insert(0,Code);
        }
        hub.Save(); Populate(Favorites,favorites); SetValid(true);
    }
    void Undo(object sender,RoutedEventArgs e)=>Reload();
    void ApplyClick(object sender,RoutedEventArgs e)
    {
        // 只在确认时合并灯光字段，保留预览过程中实体旋钮和风扇设置的最新值。
        var p=hub.Current.Copy();
        if(p.Light==mode && p.Color==Code){hub.Notify("当前灯光配置未变化");return;}
        p.Light=mode; p.Color=Code;
        if(mode==3)
        {
            var recent=hub.Config.Recent;
            recent.Remove(Code);recent.Insert(0,Code);
            if(recent.Count>12) recent.RemoveRange(12,recent.Count-12);
            Populate(Recent,recent);
        }
        hub.Apply(p);
        hub.Notify(hub.Connected?"已提交灯光设置":"设备未连接，已保存灯光设置");
    }
}
