using System;

namespace ZCooler;

public record Sample(DateTime Time, double? Cpu, double? Gpu, double? CpuW, double? GpuW)
{
    public bool AfterIdle {get;init;}
    public bool ConnectFrom(DateTime previous) => Time>previous && (Time-previous).TotalSeconds <= (AfterIdle?18:4);
}

/// <summary>输入为同一采样周期数据；只在跨越降档边界时暂时保持上一个档位。</summary>
public sealed class Thermal
{
    private static readonly TimeSpan Delay = TimeSpan.FromSeconds(5);
    private DateTime? _missingSince, _belowSince;
    private int _index;
    public bool Fault { get; private set; }

    internal static bool Valid(double? value) => value is >= 0 and < double.PositiveInfinity;

    public double? Update(Sample sample)
    {
        var time = sample.Time;
        double high = Math.Max(Valid(sample.Cpu) ? sample.Cpu!.Value : -1,
                               Valid(sample.Gpu) ? sample.Gpu!.Value : -1);
        if (high < 0)
        {
            _belowSince = null;
            if (_missingSince is null || time < _missingSince) _missingSince = time;
            if (!Fault && time - _missingSince.Value < Delay) return null;
            Fault = true;
            _index = 7;
            return 99.9;
        }

        Fault = false;
        _missingSince = null;
        double next = Protocol.WireValue(high);
        int wanted = Protocol.Index(next);
        if (wanted < _index)
        {
            int floor = 55 + 5 * _index;
            if (next > floor - 2) _belowSince = null;
            else if (_belowSince is null || time < _belowSince) _belowSince = time;
            if (_belowSince is null || time - _belowSince.Value < Delay) return floor;
        }
        _belowSince = null;
        _index = wanted;
        return next;
    }
}
