using System;
using System.Drawing;
using Point = System.Drawing.Point;
using System.Windows;
using F = System.Windows.Forms;

namespace ZCooler;

public sealed class DesktopService : IDisposable
{
    private readonly Hub hub;
    private readonly Action show, exit;
    private readonly F.NotifyIcon tray = new();
    readonly F.Timer hoverTimer=new(){Interval=300};
    readonly TrayHover hover=new();
    Point overPoint;
    IntPtr overWindow;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern IntPtr WindowFromPoint(Point point);

    // NotifyIcon 没有 MouseLeave。仅悬停期间核对最后一次移入坐标及其窗口，
    // 鼠标静止时不超时，折叠区关闭或指针移出后自动结束。
    void TrayMove(object? sender,F.MouseEventArgs args)
    {
        if(disposed)return;
        overPoint=F.Cursor.Position;
        overWindow=WindowFromPoint(overPoint);
        hover.Enter();hub.SetTrayHover(true);hoverTimer.Start();
    }
    void CheckHover(object? sender,EventArgs args)
    {
        bool inside=F.Cursor.Position==overPoint && overWindow!=IntPtr.Zero && WindowFromPoint(overPoint)==overWindow;
        if(hover.Check(inside,Environment.TickCount64))return;
        hoverTimer.Stop();hub.SetTrayHover(false);
    }
    private readonly F.ContextMenuStrip menu = new();
    private readonly HotKeys hot;
    private readonly Icon logo = LoadLogo();
    private string[] keys = ["","",""];
    private bool disposed, startup, minimized;
    private bool connecting;
    private readonly Font menuFont=new("Microsoft YaHei UI",9);
    private static readonly string[] Fans = ["自动","安静","性能","狂暴","关闭"];
    private static readonly string[] Lights = ["RGB 循环","RGB 流水","温度颜色","单色常亮","关闭"];

    internal static Icon LoadLogo()
    {
        using var stream = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app128.ico")).Stream;
        using var original = new Icon(stream);
        return (Icon)original.Clone();
    }

    public DesktopService(Window window, Hub hub, Action show, Action exit)
    {
        this.hub=hub; this.show=show; this.exit=exit;
        menu.Font=menuFont;menu.ShowImageMargin=false;menu.ShowCheckMargin=true;
        menu.Padding=new F.Padding(2,3,2,3);
        startup=hub.Config.RunAtStartup; minimized=hub.Config.StartMinimized;
        hot = new HotKeys(window, Cycle);
        try { hot.Set(hub.Config.Keys); keys=(string[])hub.Config.Keys.Clone(); }
        catch(Exception e) { hub.Notify("快捷键注册失败："+e.Message); }
        menu.Opening += (_,e)=>{BuildMenu(menu,hub,show,exit,ConnectLast,Measurements());e.Cancel=false;};
        tray.ContextMenuStrip=menu;
        tray.MouseMove+=TrayMove;
        hoverTimer.Tick+=CheckHover;
        tray.MouseClick += (_,e)=>
        {
            if(e.Button!=F.MouseButtons.Left || disposed) return;
            show();
        };
        tray.BalloonTipClicked += (_,_)=>show();
        Refresh(); tray.Visible=true;
    }

    private void Cycle(int index)
    {
        if(disposed) return;
        if(index==1){hub.TogglePower();return;}
        var p=hub.Current.Copy();
        if(index==0) p.Fan=(p.Fan+1)%5;
        else p.Light=(p.Light+1)%5;
        hub.Apply(p);
    }

    private static F.ToolStripMenuItem Item(string label,Action click,bool selected=false)
    {
        var item=new F.ToolStripMenuItem(label.Replace("&","&&")){Checked=selected};
        item.Click+=(_,_)=>click();return item;
    }

    private string Measurements(string separator="   ")
    {
        var s=hub.Latest;
        static string N(double? v)=>v?.ToString("0.#")??"--";
        return $"CPU {N(s?.Cpu)}°C / {N(s?.CpuW)}W{separator}GPU {N(s?.Gpu)}°C / {N(s?.GpuW)}W";
    }

    private async void ConnectLast()
    {
        if(disposed || connecting || hub.Connected)return;
        var c=hub.Config;
        var id=c.Com?c.Port:c.Address;
        if(string.IsNullOrWhiteSpace(id)){((MainWindow)Application.Current.MainWindow).ShowDevices();return;}
        connecting=true;
        try
        {
            var name=!c.Com && c.Known.TryGetValue(id,out var alias)?alias:"ZCooler";
            await hub.ConnectAsync(c.Com,id,name);
            if(!disposed)tray.ShowBalloonTip(1800,"ZCooler","正在连接 · "+(c.Com?id:name),F.ToolTipIcon.Info);
        }
        catch(Exception ex){if(!disposed){hub.Notify(ex.Message);tray.ShowBalloonTip(3000,"连接失败",ex.Message,F.ToolTipIcon.Warning);}}
        finally{connecting=false;}
    }

    internal static void BuildMenu(F.ContextMenuStrip strip,Hub hub,Action show,Action exit,Action connect,string readings)
    {
        var items=strip.Items;
        while(items.Count>0) {var old=items[0];items.RemoveAt(0);old.Dispose();}
        var c=hub.Config;
        var id=c.Com?c.Port:c.Address;
        var status=hub.Connection;
        items.Add(Item("ZCooler  /  "+(status.Length>26?status[..25]+"…":status),show));
        items.Add(new F.ToolStripLabel(readings));
        items.Add(new F.ToolStripSeparator());
        if(!hub.Connected)
        {
            var join=Item(string.IsNullOrWhiteSpace(id)?"连接散热器   ·   选择设备":"连接散热器   ·   "+(c.Com?id:"蓝牙直连"),connect);
            join.Tag="connect";join.ToolTipText=id;items.Add(join);
        }
        if(hub.Connected || (status!="未连接" && status!="已断开" && !status.StartsWith("未连接 ·")))
            items.Add(Item(hub.Connected?"断开散热器":"停止连接 / 重试",async ()=>{try{await hub.DisconnectAsync();}catch(Exception e){hub.Notify(e.Message);}}));
        items.Add(new F.ToolStripSeparator());
        items.Add(Item("散热器总开关",()=>hub.TogglePower(),hub.Power));
        var p=hub.Current;
        var fan=new F.ToolStripMenuItem("风扇  ·  "+Fans[p.Fan]);
        var light=new F.ToolStripMenuItem("灯光  ·  "+Lights[p.Light]);
        var scene=new F.ToolStripMenuItem("场景  ·  "+p.Name.Replace("&","&&"));
        items.Add(fan);
        for(int i=0;i<5;i++)
        {
            int mode=i;
            fan.DropDownItems.Add(Item(Fans[i],()=>{var x=hub.Current.Copy();x.Fan=mode;hub.Apply(x);},mode==p.Fan));
            light.DropDownItems.Add(Item(Lights[i],()=>{var x=hub.Current.Copy();x.Light=mode;hub.Apply(x);},mode==p.Light));
        }
        foreach(var profile in hub.Config.Profiles) scene.DropDownItems.Add(Item(profile.Name,()=>hub.Select(profile.Name),profile.Name==p.Name));
        items.Add(light);items.Add(scene);
        items.Add(new F.ToolStripSeparator());
        items.Add(Item("打开控制中心",show));
        items.Add(Item("退出 ZCooler",exit));
        var dark=((System.Windows.Media.SolidColorBrush)Application.Current.Resources["Card"]).Color.R<128;
        new TrayStyle(dark).Apply(strip);
    }

    public void Refresh()
    {
        if(disposed)return;
        if(tray.Icon!=logo)tray.Icon=logo;
        string output=!hub.Connected ? "未连接" : hub.Pwm is int pwm ? $"{pwm}%" : "--%";
        string text="ZCooler · "+output+"\n"+Measurements("\n");
        if(hub.Connected && hub.Fault) text+="\n温度异常";
        if(text.Length>120)text=text[..120];
        if(tray.Text!=text)tray.Text=text;
    }

    public void Alert(string message)
    {
        if(!disposed && hub.Config.Notifications && !string.IsNullOrWhiteSpace(message))
            tray.ShowBalloonTip(4000,"ZCooler",message,F.ToolTipIcon.Info);
    }

    public void Configure()
    {
        var c=hub.Config;
        try
        {
            hot.Set(c.Keys);
            if(startup!=c.RunAtStartup || c.RunAtStartup && minimized!=c.StartMinimized)
                StartupTask.Set(c.RunAtStartup,c.StartMinimized);
            startup=c.RunAtStartup;minimized=c.StartMinimized;
            keys=(string[])c.Keys.Clone();
        }
        catch(Exception ex)
        {
            try {hot.Set(keys);}
            catch(Exception rollback){hub.Notify("快捷键恢复失败："+rollback.Message);}
            throw new InvalidOperationException("Windows 设置失败："+ex.Message,ex);
        }
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;hoverTimer.Dispose();hot.Dispose();tray.Visible=false;tray.Dispose();menu.Dispose();
        logo.Dispose();menuFont.Dispose();
    }
}
