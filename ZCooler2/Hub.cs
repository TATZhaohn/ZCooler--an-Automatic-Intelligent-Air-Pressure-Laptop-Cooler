using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ZCooler;
public record Device(string Name,string Id,bool Paired);

// UI 命令与状态投影。采集和温度帧发送均不等待 Dispatcher。
public sealed class Hub : IAsyncDisposable
{
    readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    readonly Store store;
    readonly Scenes scenes = new();
    readonly CancellationTokenSource stop = new();
    readonly Queue<Sample> history = new();
    readonly Queue<string> logs = new();
    readonly object gate = new();
    Task worker = Task.CompletedTask;
    readonly SampleSchedule clock = new();
    volatile int interval;
    volatile bool visible, diagnostics, hovering;
    public void SetTrayHover(bool value)
    {
        if(hovering==value)return;
        hovering=value;
        if(!visible && !Connected)clock.Wake(immediate:false);
    }
    public event Action? Sampled;
    public void SetView(bool shown,bool showDiagnostics)
    {
        bool reschedule=shown!=visible && !Connected && !hovering;
        visible=shown; diagnostics=shown && showDiagnostics;
        if(reschedule && !worker.IsCompleted)clock.Wake(immediate:shown);
    }
    volatile bool trace, reset;
    bool everConnected;
    string? pendingName;
    public LinkManager Link {get;} = new();
    public Settings Config {get;private set;}
    Profile selected;
    Profile? deviceState;
    public Profile Current {get {if(deviceState!=null)deviceState.Name=selected.Name;return deviceState??selected;} private set {selected=value;deviceState=null;}}
    public bool Connected => Link.Connected;
    public bool Power => Config.Power;
    public bool Paused {get;private set;}
    public string Connection {get;private set;}="未连接";
    public DateTime? ConnectedAt {get;private set;}
    public int Reconnects {get;private set;}
    public Sample[] History {get{lock(gate)return history.ToArray();}}
    string[]? logSnapshot;
    public string[] Logs {get{lock(gate)return logSnapshot??=logs.ToArray();}}
    public Sample? Latest {get;private set;}
    public Sample Peaks {get;private set;}=new(DateTime.Now,null,null,null,null);
    public string Sensors {get;private set;}="等待硬件初始化";
    public bool Fault {get;private set;}
    volatile Profile? predictionProfile;
    public double PredictionExtra {get;private set;}
    double? temperature;
    public double? Temperature {get{lock(gate)return temperature;}private set{lock(gate)temperature=value;}}
    public int? Pwm => !Connected || (Power && Current.Fan==0 && Temperature==null) ? null : Protocol.Pwm(Current,Power,Temperature??0);
    public event Action? Updated, Configuring;
    public event Action<string>? Notice, Alarm;
    public Hub(Store? storage=null)
    {
        store=storage??new Store(); Config=store.Load(); trace=Config.Trace;
        interval=Config.SampleIntervalMs;
        Link.StopAfterSix=Config.StopAfterSix;
        selected=Find(Config.Active);
        Link.Trace+=line=>{if(trace || !(line.StartsWith('→')||line.StartsWith('←'))) Log(line);};
        Link.Received+=s=>Post(()=>Receive(s));
        Link.Changed+=_=>{if(Connected)clock.Wake();else predictionProfile=null;};
        Link.Changed+=text=>Post(()=>{
            Connection=text; Log(text);
            if(!Connected && ConnectedAt!=null){ConnectedAt=null; Alert("散热器已断开");}
        });
    }
    void Post(Action action)=>ui.BeginInvoke(new Action(()=>{if(!stop.IsCancellationRequested)action();}));
    public async Task StartAsync()
    {
        SystemEvents.PowerModeChanged+=Wake;
        worker=Task.Run(SampleLoop);
        if(!string.IsNullOrEmpty(store.Message)) Notify(store.Message);
        string id=Config.Com?Config.Port:Config.Address;
        if(Config.AutoConnect && id.Length>0) await Link.ConnectAsync(Config.Com,id,true,false);
    }
    void Wake(object sender,PowerModeChangedEventArgs e){if(e.Mode==PowerModes.Resume){reset=true;clock.Wake();}}
    void Log(string text){lock(gate){logSnapshot=null;if(logs.Count>=500)logs.Dequeue();logs.Enqueue($"{DateTime.Now:HH:mm:ss}  {text}");}}
    public void Notify(string text){Log(text);Notice?.Invoke(text);}
    void Alert(string text){Notify(text);if(Config.Notifications) Alarm?.Invoke(text);}
    public void ClearTrends()
    {
        // 仅清除图表与导出使用的队列。Latest、温控迟滞和预测模型独立保留。
        lock(gate){history.Clear();Peaks=new(DateTime.Now,null,null,null,null);}
    }
    static double? Max(double? a,double? b)=>a==null?b:b==null?a:Math.Max(a.Value,b.Value);
    async Task SampleLoop()
    {
        Forecast? thermal=null;
        bool idleWait=false;
        MonitorService? monitor=null;
        try
        {
            while(!stop.IsCancellationRequested)
            {
                long started=Environment.TickCount64;
                Sample s;
                try
                {
                    if(reset){reset=false;idleWait=false;monitor?.Dispose();monitor=null;thermal=null;}
                    monitor??=new MonitorService(); s=monitor.Read(diagnostics); Sensors=monitor.Diagnostics;
                }
                catch(Exception ex){Sensors=ex.Message;Log("采集失败："+ex.Message);s=new(DateTime.Now,null,null,null,null);}
                if(idleWait)s=s with {AfterIdle=true};
                idleWait=false;
                bool online=Connected;
                double? temp;
                if(online)
                {
                    thermal??=new Forecast();
                    temp=thermal.Update(s,predictionProfile);
                    if(temp.HasValue && Connected)Link.Send(Protocol.Temperature(temp.Value));
                }
                else
                {
                    thermal=null;
                    temp=Max(s.Cpu,s.Gpu); // 离线仅供界面预览，不执行温控或发送帧。
                }
                bool fault=thermal?.Fault??false;
                bool changed=online && Fault!=fault;
                lock(gate)
                {
                    Latest=s;Temperature=temp;Fault=fault;PredictionExtra=thermal?.Extra??0;
                    history.Enqueue(s);
                    while(history.Count>1801 || s.Time-history.Peek().Time>TimeSpan.FromMinutes(30))history.Dequeue();
                    Peaks=new(s.Time,Max(Peaks.Cpu,s.Cpu),Max(Peaks.Gpu,s.Gpu),Max(Peaks.CpuW,s.CpuW),Max(Peaks.GpuW,s.GpuW));
                }
                if(changed)Post(()=>Alert(Fault?"温度持续不可用 · 请求 99.9°C 保护档，请检查权限和传感器":"温度采集已恢复"));
                Post(()=>Sampled?.Invoke());
                // 悬停只重算截至时间；新鲜读数复用，重连/恢复则立即采样。
                while(!stop.IsCancellationRequested)
                {
                    int period=SampleSchedule.Interval(interval,visible,Connected,hovering);
                    idleWait |= period==15000;
                    int delay=SampleSchedule.Remaining(period,Environment.TickCount64-started);
                    if(!await clock.WaitAsync(delay,stop.Token) || clock.TakeImmediate())break;
                }
            }
        }
        catch(OperationCanceledException) when(stop.IsCancellationRequested){}
        finally{monitor?.Dispose();}
    }
    void Receive(Status s)
    {
        if(!Connected)return;
        bool initial=ConnectedAt==null;
        if(initial)
        {
            ConnectedAt=DateTime.Now;if(everConnected)Reconnects++;everConnected=true;
            if(!Config.Com && !Config.Known.ContainsKey(Config.Address)) Config.Known[Config.Address]=pendingName??"ZCooler";
            Log("已验证 ZCooler");
        }
        else if(Config.AutoScenes)Paused=true;
        // 首包仅合并设备可反馈的四项，不用旧模式覆盖实体操作。
        Config.Power=s.Power;deviceState=selected.Copy();deviceState.Fan=s.Fan;deviceState.Speed=s.Speed;deviceState.Light=s.Light;
        if(initial)Send();else SyncForecast();
        Save();Updated?.Invoke();
    }
    public async Task ConnectAsync(bool com,string id,string name)
    {
        await DisconnectAsync(); pendingName=name; Config.Com=com;
        if(com)Config.Port=id;else Config.Address=id;
        await Link.ConnectAsync(com,id,Config.AutoConnect);
    }
    public async Task DisconnectAsync(){await Link.DisconnectAsync();ConnectedAt=null;Connection="已断开";}
    public void SetAuto(bool auto){Config.AutoConnect=auto;Link.SetAuto(auto);Save();}
    public void SetSync(bool enabled){Config.SyncPower=enabled;Send();Save();}
    public void TogglePower(){Config.Power=!Power;Manual();}
    public void Save(){trace=Config.Trace;Link.StopAfterSix=Config.StopAfterSix;store.Save(Config);}
    public void Configure()
    {
        Configuring?.Invoke();
        if(interval!=Config.SampleIntervalMs){interval=Config.SampleIntervalMs;clock.Wake();}
    }
    void SyncForecast()=>predictionProfile=Connected && Power && Forecast.Eligible(Current)?Current:null;
    void Send(){SyncForecast();if(Connected)Link.Send(Protocol.Settings(Current,Power,Config.SyncPower));}
    Profile Find(string name)=>Config.Profiles.FirstOrDefault(p=>p.Name==name)??Config.Profiles[0];
    void Manual(){Paused=Config.AutoScenes;Send();Save();Updated?.Invoke();}
    public void Apply(Profile p)
    {
        Protocol.Settings(p,Power,Config.SyncPower);
        int i=Config.Profiles.IndexOf(selected);if(i<0)return;
        Current=Config.Profiles[i]=p;Manual();
    }
    public void Select(string name){Current=Find(name);Config.Active=Current.Name;Manual();}
    public void Replace(Settings config){Config=config;Current=Find(config.Active);Manual();}
    public void ResumeScenes(){Paused=false;CheckScenes(true);Save();Updated?.Invoke();}
    public void CheckScenes(bool force=false)
    {
        if(Paused || (!Config.AutoScenes&&!force))return;
        try
        {
            var p=Find((Config.AutoScenes?scenes.Evaluate(Config):null)??Config.Active);
            if(selected==p && !force)return;
            Current=p;Send();Updated?.Invoke();Notify("已切换到场景 · "+p.Name);
        }catch(Exception ex){Log("场景检测："+ex.Message);}
    }
    public async ValueTask DisposeAsync()
    {
        SystemEvents.PowerModeChanged-=Wake;stop.Cancel();
        await Task.WhenAll(worker,Link.DisposeAsync().AsTask(),store.DisposeAsync().AsTask());
        clock.Dispose();
        stop.Dispose();
    }
}
