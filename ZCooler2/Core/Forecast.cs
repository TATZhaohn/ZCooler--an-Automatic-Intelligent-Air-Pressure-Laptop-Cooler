using System;
namespace ZCooler;

// 独立跟踪两路传感器；经典控制器始终并行运行，作为输出下限和回退路径。
internal sealed class Forecast
{
    sealed class Channel
    {
        double last,baseline,slope,previousRise;
        int samples;
        public void Clear()=>samples=0;
        public double? Estimate(double? temperature,double? watts,double dt,int level,double pwm)
        {
            if(!Thermal.Valid(temperature)||!Thermal.Valid(watts)) {Clear();return null;}
            double t=temperature!.Value,w=watts!.Value;
            if(samples==0){samples=1;last=t;baseline=w;slope=previousRise=0;return null;}
            double rate=Math.Clamp((t-last)/dt,-4,4);
            last=t;
            slope+=(rate-slope)*(1-Math.Exp(-dt/3));
            double rise=Math.Clamp((w-baseline)/Math.Max(12,baseline),0,2);
            baseline+=(w-baseline)*(1-Math.Exp(-dt/15));
            double sustained=Math.Min(previousRise,rise);previousRise=rise;
            if(samples<3)samples++;
            if(samples<3 || rate<0 || sustained<0.15)return t;
            double extra=(Math.Max(0,slope)*(3+level)+sustained*level)*(1-pwm/125);
            return t+Math.Clamp(extra,0,4+2*level);
        }
    }
    readonly Channel cpu=new(),gpu=new();
    readonly Thermal classic=new();
    Thermal? boosted;
    DateTime last;
    Profile? previous;
    double pwm;
    public double Extra {get;private set;}
    public bool Fault=>classic.Fault;
    public static bool Eligible(Profile p)
    {
        if(p.Fan!=0 || p.Prediction is <1 or >3)return false;
        for(int i=1;i<8;i++)if(p.Curve[i]<p.Curve[i-1])return false;
        return true;
    }
    public double? Update(Sample s,Profile? profile)
    {
        var floor=classic.Update(s);Extra=0;
        double dt=(s.Time-last).TotalSeconds;last=s.Time;
        if(profile!=previous || dt is <=0 or >4 || s.AfterIdle || floor==null || Fault)
        {
            cpu.Clear();gpu.Clear();boosted=null;pwm=0;
        }
        previous=profile;
        if(profile==null || !Eligible(profile) || floor==null || Fault)return floor;
        if(boosted==null)pwm=Protocol.Pwm(profile,true,floor.Value);
        var c=cpu.Estimate(s.Cpu,s.CpuW,dt,profile.Prediction,pwm);
        var g=gpu.Estimate(s.Gpu,s.GpuW,dt,profile.Prediction,pwm);
        double output=floor.Value;
        if((!Thermal.Valid(s.Cpu)||c.HasValue) && (!Thermal.Valid(s.Gpu)||g.HasValue))
        {
            boosted??=new Thermal();
            var predicted=boosted.Update(s with {Cpu=c,Gpu=g});
            output=Math.Max(output,predicted??output);
        }
        else boosted=null;
        Extra=output-floor.Value;
        pwm+=(Protocol.Pwm(profile,true,output)-pwm)*(1-Math.Exp(-Math.Max(0,dt)/4));
        return output;
    }
}
