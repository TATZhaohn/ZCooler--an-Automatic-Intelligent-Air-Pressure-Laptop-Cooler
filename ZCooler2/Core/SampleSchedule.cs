using System;
using System.Threading;
using System.Threading.Tasks;

namespace ZCooler;

// 单消费者。唤醒信号最多保留一次，避免重连事件堆积或并发访问硬件。
internal sealed class SampleSchedule : IDisposable
{
    readonly SemaphoreSlim signal = new(0,1);
    bool disposed;
    int force;
    public static int Interval(int configured, bool visible, bool connected,bool hovering=false) =>
        visible || connected || hovering ? configured : 15000;
    public static int Remaining(int period,long elapsed) => (int)Math.Max(0,period-elapsed);
    public void Wake(bool immediate=true)
    {
        if(immediate)Interlocked.Exchange(ref force,1);
        lock(signal) if(!disposed && signal.CurrentCount==0) signal.Release();
    }
    public bool TakeImmediate()=>Interlocked.Exchange(ref force,0)!=0;
    public Task<bool> WaitAsync(int ms, CancellationToken stop) => signal.WaitAsync(ms,stop);
    public void Dispose() { lock(signal){disposed=true;signal.Dispose();} }
}

internal sealed class TrayHover
{
    long? left;
    public bool Active {get;private set;}
    public void Enter(){Active=true;left=null;}
    public bool Check(bool stillOver,long now)
    {
        if(stillOver)left=null;
        else if(now-(left??=now)>=3000)Active=false;
        return Active;
    }
}
