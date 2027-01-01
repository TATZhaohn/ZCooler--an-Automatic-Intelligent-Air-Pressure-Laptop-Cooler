using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
namespace ZCooler;
public partial class MainWindow : Window
{
    readonly Hub hub;
    DesktopService? desktop;
    readonly DispatcherTimer timer=new(){Interval=TimeSpan.FromSeconds(1)};
    readonly string[] labels=["设备概览","风扇控制","灯光控制","场景配置","设备连接","运行诊断","软件设置"];
    readonly UserControl?[] pages=new UserControl?[7];
    readonly Button[] buttons=new Button[7];
    readonly DispatcherTimer sceneTimer=new(){Interval=TimeSpan.FromSeconds(3)};
    int active=-1;
    bool Viewing=>IsVisible && WindowState!=WindowState.Minimized;
    bool exiting;
    DateTime expiry;
    (bool startup,bool minimized,bool tray,bool notifications,int theme,int interval,string[] keys,bool sync,bool gray) previous;
    readonly Brush logoArt;
    public MainWindow(bool review)
    {
        InitializeComponent();
        logoArt=Wordmark.OpacityMask;
        logoTimer.Tick+=(_,_)=>LogoFrame();
        Icon=BitmapFrame.Create(new Uri("pack://application:,,,/Assets/app128.ico"));
        hub=new Hub(review?new Store(Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString())):null);
        Remember();Theme();
        string[] icons=["\uE80F","\uE9CA","\uEA80","\uE8A9","\uE702","\uE9D9","\uE713"];
        for(int i=0;i<labels.Length;i++)
        {
            var panel=new StackPanel{Orientation=Orientation.Horizontal};
            panel.Children.Add(new TextBlock{Text=icons[i],FontFamily=new FontFamily("Segoe MDL2 Assets"),FontSize=16,VerticalAlignment=VerticalAlignment.Center,Width=31});
            panel.Children.Add(new TextBlock{Text=labels[i]});
            var b=buttons[i]=new Button{Content=panel,HorizontalContentAlignment=HorizontalAlignment.Left,Padding=new Thickness(15,12,8,12),Margin=new Thickness(0,i==4?23:3,0,2)};
            int index=i;b.Click+=(_,_)=>Go(index);Nav.Children.Add(b);
        }
        hub.Notice+=s=>{expiry=DateTime.Now.AddSeconds(6);Message.Text=s;Message.ToolTip=s;Message.Visibility=Visibility.Visible;};
        hub.Alarm+=s=>desktop?.Alert(s);
        hub.Configuring+=Configure;
        hub.Updated+=()=>{foreach(var p in pages)switch(p){case FanPage f:f.Reload();break;case LightPage l:l.Reload();break;case ScenesPage sc:sc.Reload();break;case DevicePage d:d.Reload();break;} SyncScenes();desktop?.Refresh();if(Viewing)Refresh();};
        hub.Sampled+=()=>desktop?.Refresh();
        hub.Link.Changed+=_=>Dispatcher.BeginInvoke(new Action(()=>{if(!exiting){desktop?.Refresh();SyncScenes();SyncLogo();}}));
        timer.Tick+=(_,_)=>{SyncScenes();Refresh();};
        sceneTimer.Tick+=(_,_)=>{hub.CheckScenes();SyncScenes();};
        Closing+=(_,e)=>{if(exiting)return;e.Cancel=true;if(hub.Config.MinimizeToTray)Hide();else Dispatcher.BeginInvoke(Exit);};
        IsVisibleChanged+=(_,_)=>SyncView();StateChanged+=(_,_)=>SyncView();
        LocationChanged+=(_,_)=>{if(IsVisible && !fitting)QueueFit();};
    }
    void SyncScenes()=>sceneTimer.IsEnabled=!exiting && hub.Config.AutoScenes && !hub.Paused;
    void SyncView()
    {
        if(exiting)return;
        timer.IsEnabled=Viewing;
        SyncLogo();
        SyncScenes();
        if(Viewing){QueueFit();if(PageHost.Content==null)Go(Math.Max(0,active));else Refresh();}
        else ReleasePlots();
        hub.SetView(Viewing,active==5);
    }
    void ReleasePlots()
    {
        // 只回收只读监控页，保留编辑草稿及正在搜索的设备。
        if(active is 0 or 5)PageHost.Content=null;
        pages[0]=pages[5]=null;
    }
    public void Launch(bool minimized)
    {
        new WindowInteropHelper(this).EnsureHandle();
        FitScreen(true);
        DpiChanged+=(_,_)=>QueueFit();
        SystemEvents.DisplaySettingsChanged+=DisplayChanged;
        SyncCaption();
        desktop=new DesktopService(this,hub,Restore,Exit);
        SystemEvents.UserPreferenceChanged+=Preference;
        if(!minimized&&!hub.Config.StartMinimized)Show();
        SyncScenes();_ = Start();
    }
    async System.Threading.Tasks.Task Start(){try{await hub.StartAsync();}catch(Exception e){hub.Notify(e.Message);}}
    bool fitting,fitQueued;
    void QueueFit()
    {
        if(fitQueued || exiting)return;
        fitQueued=true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background,new Action(()=>{fitQueued=false;FitScreen(false);}));
    }
    void DisplayChanged(object? sender,EventArgs e)=>Dispatcher.BeginInvoke(new Action(QueueFit));
    void Preference(object sender,UserPreferenceChangedEventArgs e){if(hub.Config.Theme==2)Dispatcher.BeginInvoke(Theme);if(e.Category==UserPreferenceCategory.Desktop)DisplayChanged(sender,e);}
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern uint GetDpiForWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd,IntPtr after,int x,int y,int width,int height,uint flags);
    static double FitScale(double width,double height)=>Math.Min(1,Math.Min((width*.95-20)/1130,(height*.95-50)/745));
    void FitScreen(bool center)
    {
        if(exiting || WindowState!=WindowState.Normal)return;
        var hwnd=new WindowInteropHelper(this).Handle;
        if(hwnd==IntPtr.Zero)return;
        var area=System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;
        double dpi=GetDpiForWindow(hwnd)/96d;
        if(dpi<=0 || area.Width<100 || area.Height<100)return;
        double scale=Math.Max(.1,FitScale(area.Width/dpi,area.Height/dpi));
        var root=(FrameworkElement)Content;
        if(!center && Math.Abs(root.LayoutTransform.Value.M11-scale)<.001)return;
        fitting=true;
        root.LayoutTransform=new ScaleTransform(scale,scale);
        MinWidth=840*scale;MinHeight=520*scale;
        Width=1130*scale+20;Height=745*scale+50;
        int w=(int)Math.Round(Width*dpi),h=(int)Math.Round(Height*dpi);
        SetWindowPos(hwnd,IntPtr.Zero,area.Left+(area.Width-w)/2,area.Top+(area.Height-h)/2,w,h,0x14);
        fitting=false;
    }
    void Remember(){var c=hub.Config;previous=(c.RunAtStartup,c.StartMinimized,c.MinimizeToTray,c.Notifications,c.Theme,c.SampleIntervalMs,(string[])c.Keys.Clone(),c.LogoSync,c.LogoGrayOffline);}
    void Configure()
    {
        try{desktop?.Configure();hub.Save();Remember();Theme();SyncLogo();hub.Notify("设置已保存");}
        catch(Exception ex){var c=hub.Config;(c.RunAtStartup,c.StartMinimized,c.MinimizeToTray,c.Notifications,c.Theme,c.SampleIntervalMs,c.Keys,c.LogoSync,c.LogoGrayOffline)=previous;(pages[6] as SettingsPage)?.Reload();hub.Notify("设置未应用："+ex.Message);}
    }
    void Theme()
    {
        int t=hub.Config.Theme;
        bool light=t==1 || (t==2 && Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1) is 1);
        string[] names=["Bg","Card","Soft","Text","Muted","Accent","BorderColor"];
        string[] colors=light?["#F5F5F5","#FFFFFF","#EEEEEE","#122439","#53687C","#185BCD","#E0E0E0"]:["#0D1119","#151C28","#222E40","#F1F5FF","#A6B5CB","#78B6FF","#2B384C"];
        for(int i=0;i<names.Length;i++)Application.Current.Resources[names[i]]=new SolidColorBrush((Color)ColorConverter.ConvertFromString(colors[i]));
        SyncCaption();
    }
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attribute,ref int value,int size);
    void SyncCaption()
    {
        if(!OperatingSystem.IsWindowsVersionAtLeast(10,0,22000))return;
        var handle=new WindowInteropHelper(this).Handle;
        if(handle==IntPtr.Zero)return;
        Color BrushColor(string key)=>((SolidColorBrush)Application.Current.Resources[key]).Color;
        static int ColorRef(Color c)=>c.R | (c.G<<8) | (c.B<<16);
        var bg=BrushColor("Bg");
        int dark=bg.R<128?1:0,caption=ColorRef(bg),text=ColorRef(BrushColor("Text"));
        DwmSetWindowAttribute(handle,20,ref dark,sizeof(int));
        DwmSetWindowAttribute(handle,35,ref caption,sizeof(int));
        DwmSetWindowAttribute(handle,36,ref text,sizeof(int));
    }
    void OpenDevice(object sender,RoutedEventArgs e)=>Go(4);
    void UndoSettings(object sender,RoutedEventArgs e)=>(PageHost.Content as SettingsPage)?.Reload();
    void ApplySettings(object sender,RoutedEventArgs e)=>(PageHost.Content as SettingsPage)?.Apply();
    public void ShowDevices(){Restore();Go(4);}
    void Go(int i)
    {
        active=i;TitleLabel.Text=labels[i];hub.SetView(Viewing,i==5);
        SettingsActions.Visibility=i==6?Visibility.Visible:Visibility.Collapsed;
        for(int j=0;j<buttons.Length;j++){
            var b=buttons[j];if(i==j)b.SetResourceReference(BackgroundProperty,"Soft");else b.Background=Brushes.Transparent;
            foreach(TextBlock label in ((StackPanel)b.Content).Children)label.SetResourceReference(ForegroundProperty,i==j?"Accent":"Muted");
        }
        PageHost.Content=pages[i]??=i switch{0=>new OverviewPage(hub),1=>new FanPage(hub),2=>new LightPage(hub),3=>new ScenesPage(hub),4=>new DevicePage(hub),5=>new DiagnosticsPage(hub),_=>new SettingsPage(hub)};
        Scroll.ScrollToTop();Refresh();
        if(IsVisible && SystemParameters.ClientAreaAnimation)PageHost.BeginAnimation(OpacityProperty,new DoubleAnimation(.65,1,TimeSpan.FromMilliseconds(130)));
    }
    readonly DispatcherTimer logoTimer=new(DispatcherPriority.Background){Interval=TimeSpan.FromMilliseconds(50)};
    readonly SolidColorBrush tint=new();
    readonly LinearGradientBrush rainbow=new(){StartPoint=new Point(0,0.5),EndPoint=new Point(1,0.5)};
    int logoMode=-1;
    void SyncLogo()
    {
        if(!Viewing || exiting){logoTimer.Stop();return;}
        var profile=hub.Current;
        int mode=hub.Config.LogoMode(hub.Connected,profile.Light);
        PaintLogo(mode,profile.Color,hub.Temperature);
        logoTimer.IsEnabled=(mode is 0 or 1) && SystemParameters.ClientAreaAnimation;
    }
    void PaintLogo(int mode,string color,double? temperature)
    {
        logoMode=mode;
        if(mode==-2){Wordmark.OpacityMask=null;Wordmark.Background=logoArt;return;}
        Wordmark.OpacityMask=logoArt;
        if(mode is 0 or 1){LogoFrame();return;}
        tint.Color=mode switch {2=>LightPage.ThermalColor(temperature),3 when LightPage.Parse(color,out var rgb)=>rgb,_=>Color.FromRgb(145,152,162)};
        Wordmark.Background=tint;
    }
    void LogoFrame()
    {
        if(logoMode is not (0 or 1))return;
        double phase=SystemParameters.ClientAreaAnimation?LightPage.Phase:0;
        if(logoMode==0){tint.Color=LightPage.Hsv(phase,1,1);Wordmark.Background=tint;return;}
        var stops=rainbow.GradientStops;
        if(stops.Count==0)for(int i=0;i<24;i++)stops.Add(new GradientStop(Colors.Transparent,i/23d));
        for(int i=0;i<24;i++)stops[i].Color=LightPage.Hsv(phase+(23-i)*15,1,1);
        Wordmark.Background=rainbow;
    }
    void Refresh()
    {
        SyncLogo();
        Scene.Text=hub.Current.Name+(hub.Paused?" · 规则暂停":"");
        Connection.Text="●   "+hub.Connection;Connection.SetResourceReference(ForegroundProperty,hub.Connected?"Accent":"Muted");State.ToolTip=hub.Connection;
        if(expiry<DateTime.Now)
        {
            Message.Visibility=hub.Fault?Visibility.Visible:Visibility.Collapsed;
            Message.Text=hub.Fault?"温度不可用 · 保护请求 99.9°C，请检查管理员权限或传感器":"";
            Message.ToolTip=Message.Text;
        }
        switch(PageHost.Content){case OverviewPage p:p.Refresh();break;case DiagnosticsPage d:d.Refresh();break;case DevicePage c:c.Refresh();break;case FanPage f:f.Tick(hub.Temperature);break;case LightPage l:l.Tick(hub.Temperature);break;}
    }
    public void Restore(){if(exiting)return;Show();if(WindowState==WindowState.Minimized)WindowState=WindowState.Normal;Activate();}
    async void Exit()
    {
        if(exiting)return;exiting=true;timer.Stop();sceneTimer.Stop();logoTimer.Stop();Hide();SystemEvents.UserPreferenceChanged-=Preference;
        SystemEvents.DisplaySettingsChanged-=DisplayChanged;
        desktop?.Dispose();
        try{await hub.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(8));}
        catch(Exception e){MessageBox.Show(e.Message,"退出清理未完成");}
        Application.Current.Shutdown();
    }
    public async void CheckUi()
    {
        try
        {
            using var logo=DesktopService.LoadLogo();
            using(var menu=new System.Windows.Forms.ContextMenuStrip{ShowImageMargin=false,ShowCheckMargin=true})
            using(var font=new System.Drawing.Font("Microsoft YaHei UI",9))
            {
                menu.Font=font;
                menu.Padding=new System.Windows.Forms.Padding(2,3,2,3);
                DesktopService.BuildMenu(menu,hub,()=>{},()=>{},()=>{},"CPU 53.6°C / 11.6W   GPU 54.1°C / 12.9W");
                // 离屏示例：无需真实连接即可检查长地址和高亮行的布局。
                menu.Items[0].Text="ZCooler  /  已连接 · 001122334455";
                menu.Items[3].Text="断开散热器";
                menu.Items[3].Tag=null;
                menu.Items[3].ForeColor=menu.Items[0].ForeColor;
                menu.Items[3].Select();
                menu.PerformLayout();
                using var bitmap=new System.Drawing.Bitmap(menu.Width,menu.Height);
                menu.DrawToBitmap(bitmap,menu.ClientRectangle);
                bitmap.Save("check-tray.png",System.Drawing.Imaging.ImageFormat.Png);
            }
            var panel=(FrameworkElement)Content;
            // 仅离屏检查使用临时场景，覆盖预测强度与手动模式。
            hub.Config.Profiles.Add(new Profile{Name="游戏",Prediction=2,Light=2});
            hub.Config.Profiles.Add(new Profile{Name="手动",Fan=2,Speed=120,Prediction=3});
            double factor=FitScale(1280,752);
            panel.LayoutTransform=new ScaleTransform(factor,factor);
            for(int i=0;i<7;i++)
            {
                Go(i);var size=new Size(1130*factor,745*factor);
                panel.Measure(size);panel.Arrange(new Rect(size));panel.UpdateLayout();
                var shot=new RenderTargetBitmap((int)Math.Ceiling(size.Width*2),(int)Math.Ceiling(size.Height*2),192,192,PixelFormats.Pbgra32);
                shot.Render(panel);var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(shot));
                using var file=File.Create($"fit-{i}.png");png.Save(file);
            }
            panel.LayoutTransform=Transform.Identity;
            for(int i=0;i<7;i++)
            {
                Go(i);var content=(FrameworkElement)Content;
                content.Measure(new Size(1130,745));content.Arrange(new Rect(0,0,1130,745));content.UpdateLayout();
                var image=new RenderTargetBitmap(1130,745,96,96,PixelFormats.Pbgra32);image.Render(content);
                var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));using var file=File.Create($"check-{i}.png");png.Save(file);
            }
            ReleasePlots();
            if(pages[0]!=null || pages[5]!=null || pages[6]==null)throw new InvalidOperationException("页面缓存释放异常");
            Go(0);ReleasePlots();
            if(PageHost.Content!=null)throw new InvalidOperationException("概览仍挂载");
            Go(0);
            if(PageHost.Content is not OverviewPage overview)throw new InvalidOperationException("概览未重建");
            var end=DateTime.Today.AddHours(18).AddMinutes(49);
            var demo=new System.Collections.Generic.List<Sample>();
            for(int sec=0;sec<=300;)
            {
                double load=Math.Clamp(Math.Min((sec-110)/25d,(252-sec)/45d),0,1);
                demo.Add(new Sample(end.AddSeconds(sec-300),52+34*load+2*Math.Sin(sec*.15),49+31*load+Math.Sin(sec*.17),12+32*load+4*Math.Sin(sec*.33),6+78*load+5*Math.Cos(sec*.23)){AfterIdle=sec<=120 || sec>180});
                sec+=sec>=120 && sec<180?2:15;
            }
            overview.DrawTrends(demo.ToArray(),end);
            PaintLogo(-2,"#FFFFFF",60);
            if(Wordmark.Background!=logoArt || Wordmark.OpacityMask!=null)throw new InvalidOperationException("静态字标");
            PaintLogo(1,"#FFFFFF",60);
            var root=(FrameworkElement)Content;root.Measure(new Size(1130,745));root.Arrange(new Rect(0,0,1130,745));root.UpdateLayout();
            var preview=new RenderTargetBitmap(1130,745,96,96,PixelFormats.Pbgra32);preview.Render((FrameworkElement)Content);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(preview));
            using(var output=File.Create("check-trends.png"))encoder.Save(output);
            overview.ClearTrends();
            if(!overview.CpuStats.Text.Contains("暂无数据") || !overview.GpuWatts.Text.Contains("暂无数据"))throw new InvalidOperationException("趋势未清空");
            PaintLogo(3,"#00FF00",60);if(tint.Color!=Colors.Lime)throw new InvalidOperationException("单色字标");
            PaintLogo(2,"#FFFFFF",85);if(tint.Color!=Colors.Red)throw new InvalidOperationException("温度字标");
            PaintLogo(-1,"#FFFFFF",85);if(tint.Color.R!=145 || logoTimer.IsEnabled)throw new InvalidOperationException("离线字标");
            await hub.DisposeAsync();Application.Current.Shutdown();
        }catch(Exception e){File.WriteAllText("ui-failure.txt",e.ToString());Application.Current.Shutdown(1);}
    }
}
