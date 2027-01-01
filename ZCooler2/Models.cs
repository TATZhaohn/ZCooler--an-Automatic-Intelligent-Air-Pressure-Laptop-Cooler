using System;
using System.Collections.Generic;
namespace ZCooler;
public sealed class Profile
{
    public string Name {get;set;} = "日常";
    public int Fan {get;set;}
    public int Prediction {get;set;} // 0 经典，1–3 保守、均衡、积极
    public int Speed {get;set;} = 100;
    public int Light {get;set;} = 1;
    public string Color {get;set;} = "#648FFF";
    public int[] Curve {get;set;} = [10,15,20,25,30,50,80,90];
    public Profile Copy(){var p=(Profile)MemberwiseClone(); p.Curve=(int[])Curve.Clone(); return p;}
}
public sealed class Rule
{
    public string Profile {get;set;}="日常";
    public string Kind {get;set;}="Process";
    public string Value {get;set;}="";
    public int Priority {get;set;}
    public bool Enabled {get;set;}=true;
}
public sealed class Settings
{
    public List<Profile> Profiles {get;set;}=[new()];
    public string Active {get;set;}="日常";
    public bool AutoScenes {get;set;}
    public List<Rule> Rules {get;set;}=[];
    public bool Power {get;set;}=true;
    public bool SyncPower {get;set;}=true;
    public bool AutoConnect {get;set;}
    public bool StopAfterSix {get;set;}=true;
    public bool Com {get;set;}
    public string Port {get;set;}="";
    public string Address {get;set;}="";
    public Dictionary<string,string> Known {get;set;}=new();
    public List<string> Favorites {get;set;}=[];
    public List<string> Recent {get;set;}=[];
    public int Theme {get;set;} = 1;
    public bool LogoSync {get;set;}=true;
    public bool LogoGrayOffline {get;set;}=true;
    public int LogoMode(bool connected,int light) => !connected && LogoGrayOffline ? -1 :
        !LogoSync ? -2 : connected && !Power ? -1 : light;
    public int SampleIntervalMs {get;set;} = 2000;
    public bool RunAtStartup {get;set;}
    public bool StartMinimized {get;set;}
    public bool MinimizeToTray {get;set;}=true;
    public bool Notifications {get;set;}
    public bool Trace {get;set;}
    public string[] Keys {get;set;}=["","",""];
}
