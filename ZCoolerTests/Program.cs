using System;
using System.Globalization;
using System.IO;
using ZCooler;

int checks = 0;
void Check(bool condition, string name)
{
    if (!condition) throw new Exception("FAIL: " + name);
    checks++;
}
void Invalid(Action action, string name)
{
    try { action(); }
    catch (ArgumentException) { checks++; return; }
    throw new Exception("Expected rejection: " + name);
}
CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("fr-FR");
foreach(int period in new[]{1000,1500,2000,2500,3000})
foreach(bool visible in new[]{true,false})
foreach(bool connected in new[]{true,false})
    Check(SampleSchedule.Interval(period,visible,connected)==(!visible&&!connected?15000:period),"thermal cadence");
var trendTime=DateTime.Now;
var idlePoint=new Sample(trendTime,60,55,30,20){AfterIdle=true};
Check(idlePoint.ConnectFrom(trendTime.AddSeconds(-15.4)),"idle samples stay connected");
Check(!idlePoint.ConnectFrom(trendTime.AddSeconds(-30)),"missed idle cycle breaks trend");
Check(!(idlePoint with {AfterIdle=false}).ConnectFrom(trendTime.AddSeconds(-15)),"normal mode gap");
Check(!idlePoint.ConnectFrom(trendTime.AddSeconds(1)),"backward time");
var hover=new TrayHover();
hover.Enter();
Check(hover.Check(true,60000),"stationary pointer");
Check(hover.Check(false,61000)&&hover.Check(false,63999),"leave grace");
hover.Enter();
Check(hover.Check(false,64000)&&!hover.Check(false,67000),"reentry resets grace");
Check(SampleSchedule.Remaining(2000,500)==1500 && SampleSchedule.Remaining(2000,12000)==0,"fresh and stale hover");
foreach(int ms in new[]{1000,1500,2000,2500,3000})
    Check(SampleSchedule.Interval(ms,false,false,true)==ms && SampleSchedule.Interval(ms,false,true,true)==ms,"hover cadence");
using(var schedule=new SampleSchedule())
{
    schedule.Wake(false);
    Check(await schedule.WaitAsync(0,default)&&!schedule.TakeImmediate(),"hover only reschedules");
    var waiting=schedule.WaitAsync(15000,default);
    schedule.Wake();
    Check(await waiting.WaitAsync(TimeSpan.FromSeconds(1)),"reconnect wakes idle loop");
    Check(schedule.TakeImmediate(),"connection forces immediate sample");
    schedule.Wake();schedule.Wake();
    Check(await schedule.WaitAsync(0,default) && !await schedule.WaitAsync(0,default),"merge queued changes");
}
var frames=new StatusFrames();int parsed=0;
foreach(var part in new[]{"92114","2003\r","\n9211420030\n921142013\n921142003\n"})
    foreach(byte b in System.Text.Encoding.ASCII.GetBytes(part)) if(frames.Push(b) is string line && Protocol.TryParse(line,out _))parsed++;
Check(parsed==2,"split/coalesced frames and invalid recovery");
var dir=Directory.CreateTempSubdirectory("ZCooler-test-");
try
{
    var legacy=Path.Combine(dir.FullName,"config.json");
    File.WriteAllText(legacy,"{\"FanMode\":3,\"Red\":255,\"LastConnectedPort\":\"COM7\"}");
    Settings cfg;
    await using(var store=new Store(dir.FullName))cfg=store.Load();
    Check(cfg.Port=="COM7"&&!cfg.Com && cfg.Profiles[0].Fan==3 && File.Exists(legacy),"legacy migration");
    Check(cfg.SampleIntervalMs==2000,"legacy sampling default");
    Check(cfg.LogoSync && cfg.LogoGrayOffline,"legacy logo defaults");
    foreach(bool sync in new[]{true,false})foreach(bool gray in new[]{true,false})
    {
        cfg.LogoSync=sync;cfg.LogoGrayOffline=gray;
        Check(cfg.LogoMode(false,1)==(gray?-1:sync?1:-2),"offline style");
        Check(new Settings{LogoSync=sync,LogoGrayOffline=gray}.LogoMode(true,2)==(sync?2:-2),"online style");
    }
    Check(cfg.StopAfterSix && cfg.Profiles[0].Prediction==0,"safe migration");
    cfg.StopAfterSix=false;cfg.Profiles[0].Prediction=2;
    foreach(int ms in new[]{1000,1500,2000,2500,3000,1250,500,3500})
    {
        cfg.SampleIntervalMs=ms;
        await using(var writer=new Store(dir.FullName))writer.Save(cfg);
        await using var reader=new Store(dir.FullName);
        Check(reader.Load().SampleIntervalMs==(ms is 1250 or 500 or 3500?2000:ms),"sample interval "+ms);
    }
    cfg.AutoScenes=true;cfg.Profiles.Add(new Profile{Name="Night"});
    cfg.Rules.Add(new Rule{Kind="Time",Value="23:00-07:00",Profile="Night"});
    cfg.Rules.Add(new Rule{Kind="Power",Value="AC",Priority=1,Profile=cfg.Active});
    Check(Scenes.Match(cfg,new(2,0),null,()=>new())=="Night","overnight");
    Check(Scenes.Match(cfg,new(2,0),"AC",()=>new())==cfg.Active,"priority");
    Check(Scenes.Match(cfg,new(7,0),null,()=>new())==null,"end excluded");
    var file=Path.Combine(dir.FullName,"library.json");Store.Export(cfg,file);
    var imported=Store.Import(file);Check(!imported.AutoScenes && imported.Port=="" && imported.Profiles.Count==2,"portable library");
    Check(imported.Profiles[0].Prediction==2 && imported.StopAfterSix,"portable forecast only");
    await using(var settings=new Store(dir.FullName)){var saved=settings.Load();Check(!saved.StopAfterSix,"retry setting saved");Check(!saved.LogoSync && !saved.LogoGrayOffline,"logo preferences saved");}
    await using(var store=new Store(dir.FullName))store.Save(cfg);
    File.WriteAllText(Path.Combine(dir.FullName,"settings-v2.json"),"bad");
    await using(var store=new Store(dir.FullName))Check(store.Load().Port=="COM7" && store.Message.Contains("备份"),"backup");
}
finally{dir.Delete(true);}
for (int i = 0; i <= 1200; ++i)
{
    string text = Protocol.Temperature(i / 10.0);
    Check(text.Length == 7 && text.StartsWith("TATZ", StringComparison.Ordinal) &&
        int.Parse(text.AsSpan(4), CultureInfo.InvariantCulture) == Math.Min(i, 999), $"temperature {i}");
}
foreach (double v in new[] { -1.0, double.PositiveInfinity, double.NaN })
    Invalid(() => Protocol.Temperature(v), "invalid temperature");
Check(Protocol.TryParse("921142003", out var status) && status == new Status(true, 4, 200, 3), "status");
foreach (string text in new[] { "", "921", "9211420030", "921142013", "921142005", "921152003", "921242003", "9211400x3", "921１４２００３", "092110000" })
    Check(!Protocol.TryParse(text, out _), "invalid status: " + text);

var p = new Profile { Fan = 2, Speed = 89, Light = 3, Color = "#FF00Ab", Curve = [0,1,2,3,4,5,6,100] };
string frame = Protocol.Settings(p, false, true);
Check(frame.Length == 44 && frame == "0921" + "102089" + "000001002003004005006100" + "3255000171", "settings");
Invalid(() => Protocol.Settings(new Profile { Curve = [] }, true, true), "curve length");
Invalid(() => Protocol.Settings(new Profile { Speed = 201 }, true, true), "speed");
Invalid(() => Protocol.Settings(new Profile { Color = "#12345Z" }, true, true), "color");
p.Fan = 0;
Check(Protocol.Pwm(p, true, 59.9) == 0 && Protocol.Pwm(p, true, 60) == 1 && Protocol.Pwm(p, true, 100) == 100, "curve boundaries");
p.Fan = 3;
p.Speed = 200;
Check(Protocol.Pwm(p, true, 40) == 100 && Protocol.Pwm(p, false, 40) == 0, "PWM saturation");

var controller = new Thermal();
double? Read(int seconds, double? c, double? g) => controller.Update(new Sample(DateTime.UnixEpoch.AddSeconds(seconds), c, g, null, null));
Check(Read(0, 48, 40) == 48 && Read(1, 50, 72) == 72, "higher sensor");
Check(Read(2, double.NaN, 75) == 75 && Read(3, 80, null) == 80, "single sensor fallback");
Check(Read(4, 79, 72) == 80 && Read(9, 79, 72) == 80, "2 degree hysteresis");
Check(Read(10, 78, 72) == 80 && Read(14, 72, 72) == 80 && Read(15, 72, 72) == 72, "5s downshift");
Check(Read(16, 60, 100) == 99.9, "high temp clamp");
Check(Read(17, -1, double.PositiveInfinity) == null && Read(21, null, null) == null && !controller.Fault, "short outage");
Check(Read(22, null, null) == 99.9 && controller.Fault, "fault fallback");
Check(Read(23, null, 70) == 90 && !controller.Fault && Read(28, 70, 69) == 70, "recovery");
foreach(bool limit in new[]{true,false})
{
    var retry=new RetryPolicy();
    foreach(int n in new[]{2,5,10,30,30})Check(retry.Next(false,limit)==n,"initial delays");
    Check(retry.Next(false,limit)==(limit?(int?)null:120),"sixth failure");
    if(!limit)Check(retry.Next(false,false)==120,"long retry");
    Check(retry.Next(true,limit)==2 && retry.Failures==0,"verified reset");
}
foreach(int level in new[]{0,1,2,3})
foreach(bool gpu in new[]{false,true})
{
    var model=new Forecast();var policy=new Profile{Prediction=level};
    Sample Frame(int second,double t,double? w)=>gpu?new(DateTime.UnixEpoch.AddSeconds(second),45,t,10,w):new(DateTime.UnixEpoch.AddSeconds(second),t,45,w,10);
    Check(model.Update(Frame(0,55,10),policy)==55 && model.Update(Frame(2,58,70),policy)==58,"ignore first spike");
    double? predicted=model.Update(Frame(4,62,80),policy);
    Check(level==0?predicted==62:predicted>62 && predicted<=66+2*level,"bounded forecast");
    Check(model.Update(Frame(6,63,null),policy)==63,"missing watts");
    Check(model.Update(Frame(21,66,80),policy)==66,"long gap");
    policy.Fan=2;Check(model.Update(Frame(23,70,100),policy)==70,"manual bypass");
    model.Update(new(DateTime.UnixEpoch.AddSeconds(25),null,null,null,null),policy);
    Check(model.Update(new(DateTime.UnixEpoch.AddSeconds(31),null,null,null,null),policy)==99.9 && model.Fault,"failsafe");
}
var reconnectModel=new Forecast();
var smart=new Profile{Prediction=3};
for(int i=0;i<3;i++)reconnectModel.Update(new(DateTime.UnixEpoch.AddSeconds(i*2),50+i*3,null,10+i*30,null),smart);
Check(reconnectModel.Extra>0,"forecast before reconnect");
Check(reconnectModel.Update(new(DateTime.UnixEpoch.AddSeconds(6),57,null,90,null),smart.Copy())==57 && reconnectModel.Extra==0,"new session clears forecast");
Check(!Forecast.Eligible(new Profile{Prediction=3,Curve=[10,20,10,40,50,60,70,80]}),"descending PWM bypass");
Console.WriteLine($"PASS: {checks} assertions");
