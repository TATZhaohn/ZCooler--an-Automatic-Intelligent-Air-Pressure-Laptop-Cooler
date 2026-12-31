using System;
using System.Globalization;
using System.Text;

namespace ZCooler;

public record Status(bool Power, int Fan, int Speed, int Light);

/// <summary>V1.1 固件使用定长 ASCII，换行和流分帧由传输层负责。</summary>
public static class Protocol
{
    public static bool TryParse(string line, out Status status)
    {
        status = null!;
        if (line is not { Length: 9 } || !line.StartsWith("921", StringComparison.Ordinal)) return false;
        foreach (char c in line) if (!char.IsAsciiDigit(c)) return false;
        int speed = (line[5] - '0') * 100 + (line[6] - '0') * 10 + (line[7] - '0');
        if (line[3] > '1' || line[4] > '4' || line[8] > '4' || speed > 200) return false;
        status = new(line[3] == '1', line[4] - '0', speed, line[8] - '0');
        return true;
    }

    internal static double WireValue(double value)
    {
        if (!double.IsFinite(value) || value < 0) throw new ArgumentOutOfRangeException(nameof(value));
        return Math.Round(Math.Min(value, 99.9), 1, MidpointRounding.AwayFromZero);
    }

    public static string Temperature(double value) =>
        "TATZ" + ((int)Math.Round(WireValue(value) * 10)).ToString("D3", CultureInfo.InvariantCulture);

    public static string Settings(Profile p, bool power, bool sync)
    {
        if (p.Fan is < 0 or > 4 || p.Light is < 0 or > 4 || p.Speed is < 0 or > 200 ||
            p.Curve is not { Length: 8 } || Array.Exists(p.Curve, x => x is < 0 or > 100) ||
            p.Color is not { Length: 7 } || p.Color[0] != '#' ||
            !int.TryParse(p.Color.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out int rgb))
            throw new ArgumentException("设置超出 V1.1 支持范围", nameof(p));

        var frame = new StringBuilder(44).Append("0921").Append(sync ? '1' : '0').Append(power ? '1' : '0');
        void Field(int n) => frame.Append(n.ToString("D3", CultureInfo.InvariantCulture));
        frame.Append((char)('0' + p.Fan));
        Field(p.Speed);
        foreach (int speed in p.Curve) Field(speed);
        frame.Append((char)('0' + p.Light));
        Field(rgb >> 16);
        Field((rgb >> 8) & 255);
        Field(rgb & 255);
        return frame.ToString();
    }

    internal static int Index(double temperature) => Math.Clamp(((int)WireValue(temperature) - 55) / 5, 0, 7);

    // 固件手动模式基准是 8 位 PWM，不是转速百分比。自动模式显示用户选定档位。
    public static int Pwm(Profile p, bool power, double temperature)
    {
        if (!power || p.Fan == 4) return 0;
        if (p.Fan == 0) return Math.Clamp(p.Curve[Index(temperature)], 0, 100);
        int basis = p.Fan switch { 1 => 38, 2 => 92, 3 => 128, _ => 0 };
        int duty = Math.Clamp(basis * Math.Clamp(p.Speed, 0, 200) / 100, 0, 255);
        return (int)Math.Round(100.0 * duty / 255);
    }
}
