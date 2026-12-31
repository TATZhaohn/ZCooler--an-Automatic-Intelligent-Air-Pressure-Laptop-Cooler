using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace ZCooler;

public sealed class Scenes
{
    [StructLayout(LayoutKind.Sequential)]
    private struct PowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public uint BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out PowerStatus status);

    private static string ProcessName(string value) =>
        value.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? value[..^4] : value;

    private static bool Window(string? value, out TimeOnly start, out TimeOnly end)
    {
        start = end = default;
        return value is {Length:11} && value[5] == '-'
            && TimeOnly.TryParseExact(value[..5], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out start)
            && TimeOnly.TryParseExact(value[6..], "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out end)
            && start != end;
    }

    internal static bool Valid(Rule rule) => rule.Priority is >= 0 and <= 999 && rule.Kind switch
    {
        "Power" => rule.Value is "AC" or "Battery",
        "Time" => Window(rule.Value, out _, out _),
        "Process" => !string.IsNullOrWhiteSpace(rule.Value) && rule.Value.Length <= 255
            && rule.Value.Trim() == rule.Value && !string.IsNullOrWhiteSpace(ProcessName(rule.Value))
            && rule.Value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0,
        _ => false
    };

    private static HashSet<string> Running()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                try { names.Add(process.ProcessName); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
                { /* 进程在枚举后退出，或系统限制访问。 */ }
            }
        }
        return names;
    }

    public string? Evaluate(Settings config)
    {
        if (!config.AutoScenes || config.Rules.Count == 0) return null;
        string? power = null;
        if (config.Rules.Any(r => r.Enabled && r.Kind == "Power") && GetSystemPowerStatus(out var status))
            power = status.ACLineStatus switch { 0 => "Battery", 1 => "AC", _ => null };
        return Match(config, TimeOnly.FromDateTime(DateTime.Now), power, Running);
    }

    // 本地时间，左闭右开；同优先级保持用户添加顺序。没有应用规则时不访问进程表。
    public static string? Match(Settings config, TimeOnly now, string? power, Func<HashSet<string>> processes)
    {
        if (!config.AutoScenes) return null;
        HashSet<string>? running = null;
        foreach (var r in config.Rules.Where(r => r.Enabled).OrderByDescending(r => r.Priority))
        {
            bool match = r.Kind switch
            {
                "Process" => (running ??= processes()).Contains(ProcessName(r.Value)),
                "Time" => Window(r.Value, out var from, out var to) && now.IsBetween(from, to),
                "Power" => power != null && power == r.Value,
                _ => false
            };
            if (match && config.Profiles.Any(p => p.Name == r.Profile)) return r.Profile;
        }
        return null;
    }
}
