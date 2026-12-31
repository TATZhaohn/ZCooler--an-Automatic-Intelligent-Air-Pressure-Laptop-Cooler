using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Principal;
using LibreHardwareMonitor.Hardware;

namespace ZCooler;

/// <summary>在调用 Read 的后台线程延迟开启监控；每次只更新一次每个硬件。</summary>
public sealed class MonitorService : IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<IHardware, Inputs> _cache = new();
    private Computer? _computer;
    private long _retryAt, _missingSince;
    private bool _disposed;
    private readonly bool elevated = IsElevated();
    private static bool IsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
    private volatile string _diagnostics = "等待首次采样";
    public string Diagnostics => _diagnostics;

    private sealed record Inputs(ISensor[] Temperature, ISensor[] Power, int Count);

    private static int Rank(ISensor sensor, bool cpu)
    {
        string name = sensor.Name;
        bool Has(string text) => name.Contains(text, StringComparison.OrdinalIgnoreCase);
        if (sensor.SensorType == SensorType.Power)
        {
            if (cpu) return Has("Package") ? 0 : name.Equals("CPU PPT",StringComparison.OrdinalIgnoreCase) ? 1 : -1;
            if (Has("Board") || Has("Total")) return 0;
            if (Has("Package") || name.Equals("GPU Power", StringComparison.OrdinalIgnoreCase)) return 1;
            return Has("Core") || Has("PPT") ? 2 : -1;
        }
        if (sensor.SensorType != SensorType.Temperature || Has("Distance")) return -1;
        if (!cpu) return Has("GPU Core") || Has("GPU Temperature") || Has("GPU Edge") ? 0 : -1;
        if (Has("Package") || Has("Tctl/Tdie") || Has("Tdie")) return 0;
        if (Has("Tctl") || Has("Core Max")) return 1;
        if (Has("Core") || Has("CCD")) return 2;
        return -1;
    }

    private static Inputs Find(ISensor[] sensors, bool cpu)
    {
        ISensor[] Candidates(SensorType type) => sensors.Where(s => s.SensorType == type && Rank(s, cpu) >= 0)
            .OrderBy(s => Rank(s, cpu)).ToArray();
        return new(Candidates(SensorType.Temperature), Candidates(SensorType.Power), sensors.Length);
    }

    // 优先使用整体传感器；仅当整体读数不可用时才退回最热核心。
    private static double? Select(ISensor[] candidates, bool cpu, out string name)
    {
        name = "无读数";
        int rank = int.MaxValue;
        double? value = null;
        foreach (var s in candidates)
        {
            if (Rank(s, cpu) > rank) break;
            if (s.Value is not float v || !Thermal.Valid(v) || value >= v) continue;
            if (v == 0 && (cpu || s.SensorType == SensorType.Temperature)) continue;
            value = v;
            rank = Rank(s, cpu);
            name = s.Name;
        }
        return value;
    }

    public Sample Read(bool diagnostics=true)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            double? cpu = null, gpu = null, cpuW = null, gpuW = null;
            List<string>? notes = diagnostics ? new() : null;
            long now = Environment.TickCount64;
            if (now < _retryAt) return new(DateTime.Now, null, null, null, null);
            try
            {
                if (_computer == null)
                {
                    _computer = new Computer { IsCpuEnabled = true, IsGpuEnabled = true };
                    _computer.Open();
                }
                bool missing = false;
                foreach (var device in _computer.Hardware)
                {
                    bool processor = device.HardwareType == HardwareType.Cpu;
                    if (!processor && device.HardwareType is not (HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)) continue;
                    try
                    {
                        device.Update();
                        var sensors = device.Sensors;
                        if (!_cache.TryGetValue(device, out var inputs) || inputs.Count != sensors.Length)
                            _cache[device] = inputs = Find(sensors, processor);
                        var t = Select(inputs.Temperature, processor, out string ts);
                        var w = Select(inputs.Power, processor, out string ws);
                        notes?.Add($"{device.Name} · 温度 {ts} · 功耗 {ws}");
                        if (!t.HasValue) { _cache.Remove(device); missing = true; }
                        if (processor)
                        {
                            notes?.Add("CPU 原始读数：" + string.Join(" · ", sensors.Where(x => x.SensorType is SensorType.Temperature or SensorType.Power)
                                .Select(x => $"{x.Name}={x.Value?.ToString("0.##") ?? "--"}{(x.SensorType == SensorType.Power ? "W" : "°C")}")));
                            cpu = Max(cpu, t);
                            cpuW = Max(cpuW, w);
                        }
                        else
                        {
                            gpu = Max(gpu, t);
                            gpuW = Max(gpuW, w);
                        }
                    }
                    catch (Exception ex)
                    {
                        missing = true;
                        _cache.Remove(device);
                        notes?.Add($"{device.Name}：{ex.Message}");
                    }
                }
                if (!missing && cpu.HasValue) _missingSince = 0;
                else if (_missingSince == 0) _missingSince = now;
                else if (now - _missingSince > 120_000) Close(); // 避免在每次轮询中重新探测休眠设备
                if (cpu is null || cpuW is null) notes?.Insert(0,elevated ? "CPU 读数不完整，请检查硬件监控驱动是否正常加载。" : "请退出后以管理员身份启动 ZCooler.exe。");
                notes?.Insert(0,elevated ? "运行权限：管理员" : "运行权限：普通用户");
                _diagnostics = notes==null ? "等待下一次采样…" : string.Join(Environment.NewLine, notes);
            }
            catch (Exception ex)
            {
                Close();
                _retryAt = now + 15_000;
                _diagnostics = $"监控初始化或读取失败，稍后重试：{ex.Message}";
            }
            return new(DateTime.Now, cpu, gpu, cpuW, gpuW);
        }
    }

    private static double? Max(double? first, double? second) => first is null || second > first ? second : first;

    private void Close()
    {
        _cache.Clear();
        _missingSince = _retryAt = 0;
        try { _computer?.Close(); }
        catch (Exception ex) { _diagnostics = "释放监控资源失败：" + ex.Message; }
        finally { _computer = null; }
    }

    public void Reset() { lock (_gate) Close(); }
    public void Dispose() { lock (_gate) { _disposed = true; Close(); } }
}
