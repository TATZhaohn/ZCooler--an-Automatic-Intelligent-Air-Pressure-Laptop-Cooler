using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace ZCooler;

public sealed class Store : IAsyncDisposable
{
    private readonly string path, legacy;
    private readonly Channel<byte[]> queue = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(1)
    { SingleReader = true, FullMode = BoundedChannelFullMode.DropOldest });
    private readonly Task worker;
    private bool preserveBackup;
    private volatile string message = "";
    public string Message => message;
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, MaxDepth = 16, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public Store(string? directory = null)
    {
        directory ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZCooler");
        path = Path.Combine(directory, "settings-v2.json");
        legacy = Path.Combine(directory, "config.json");
        worker = Task.Run(Persist);
    }

    private static byte[] Read(string file)
    {
        using var stream = File.OpenRead(file);
        if (stream.Length is < 2 or > 4194304) throw new InvalidDataException("配置文件为空或超过 4 MB");
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        return bytes.AsSpan().StartsWith("\uFEFF"u8) ? bytes[3..] : bytes;
    }

    private static bool Recoverable(Exception e) => e is JsonException or IOException or UnauthorizedAccessException
        or InvalidDataException or FormatException or OverflowException;

    public Settings Load()
    {
        foreach (string file in new[] { path, path + ".bak", legacy })
        {
            if (!File.Exists(file)) continue;
            try
            {
                if (file == legacy)
                {
                    var migrated = Migrate(Read(file));
                    message = "已迁移旧版偏好，原配置保留。请确认连接方式，按需重新启用登录启动。";
                    Save(migrated);
                    return migrated;
                }
                var bytes = Read(file);
                RequireProfiles(bytes);
                var config = JsonSerializer.Deserialize<Settings>(bytes, Json) ?? throw new InvalidDataException("空配置");
                Validate(config);
                if (file != path)
                {
                    message = "主配置不可用，已从备份恢复。";
                    Save(config);
                }
                return config;
            }
            catch (Exception ex) when (Recoverable(ex))
            {
                preserveBackup = true;
                message = "配置读取失败，使用默认值：" + ex.Message;
                Trace.TraceWarning("{0}: {1}", file, ex.Message);
            }
        }
        return new Settings();
    }

    private sealed class Legacy
    {
        public bool RunAtStartup {get;set;}
        public bool StartMinimized {get;set;}
        public bool MinimizeToTray {get;set;}
        public bool AutoConnect {get;set;}
        public bool SyncPower {get;set;}
        public bool MasterSwitch {get;set;} = true;
        public string LastConnectedPort {get;set;} = "";
        public int FanMode {get;set;}
        public int FanSpeedPercent {get;set;} = 100;
        public int LightMode {get;set;}
        public byte Red {get;set;} = 100;
        public byte Green {get;set;} = 150;
        public byte Blue {get;set;} = 255;
        public Dictionary<int,int>? FanCurve {get;set;}
    }

    private static Settings Migrate(byte[] bytes)
    {
        var old = JsonSerializer.Deserialize<Legacy>(bytes) ?? throw new InvalidDataException("旧配置为空");
        var config = new Settings
        {
            AutoConnect = old.AutoConnect, Port = old.LastConnectedPort ?? "", Power = old.MasterSwitch,
            SyncPower = old.SyncPower, RunAtStartup = false, StartMinimized = old.StartMinimized,
            MinimizeToTray = old.MinimizeToTray
        };
        var p = config.Profiles[0];
        p.Fan = old.FanMode;
        p.Speed = old.FanSpeedPercent;
        p.Light = old.LightMode;
        p.Color = $"#{old.Red:X2}{old.Green:X2}{old.Blue:X2}";
        if (old.FanCurve != null)
            for (int i = 0; i < 8; ++i)
                if (old.FanCurve.TryGetValue(55 + i * 5, out int value) && value is >= 0 and <= 100)
                    p.Curve[i] = value;
        Validate(config);
        return config;
    }

    private static bool Color(string? s) => s is {Length:7} && s[0] == '#' && s.Skip(1).All(Uri.IsHexDigit);
    private static bool Text(string? s, int length) => s != null && s.Length <= length && !s.Any(char.IsControl);
    internal static bool Name(string? s) => Text(s, 32) && !string.IsNullOrWhiteSpace(s) && s == s.Trim();
    private static void Validate(Settings s)
    {
        if(s.SampleIntervalMs is <1000 or >3000 || s.SampleIntervalMs%500!=0) s.SampleIntervalMs=2000;
        if (s.Profiles is not { Count: >= 1 and <= 100 } || s.Rules is not { Count: <= 256 })
            throw new InvalidDataException("需要 1 至 100 个场景，规则上限 256 条。");
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in s.Profiles)
        {
            if (p == null || !Name(p.Name) || !names.Add(p.Name)) throw new InvalidDataException("场景名无效或重复。");
            if (p.Prediction is < 0 or > 3 || p.Fan is < 0 or > 4 || p.Light is < 0 or > 4 || p.Speed is < 0 or > 200 || !Color(p.Color)
                || p.Curve is not { Length: 8 } || p.Curve.Any(i => i is < 0 or > 100))
                throw new InvalidDataException($"请检查场景「{p.Name}」的风扇、八点曲线或灯光参数。");
        }
        if (!s.Profiles.Any(p => p.Name == s.Active) || s.Rules.Any(r => r == null || !Scenes.Valid(r)
            || !s.Profiles.Any(p => p.Name == r.Profile))) throw new InvalidDataException("默认场景或关联规则无效。");
        if (!Text(s.Port, 64) || !Text(s.Address, 64) || s.Theme is < 0 or > 2
            || s.Known is not {Count: <= 512} || s.Known.Any(x => string.IsNullOrWhiteSpace(x.Key)
                || !Text(x.Key,64) || !Text(x.Value,512))
            || s.Keys is not { Length: 3 } || s.Keys.Any(k => !Text(k, 128))
            || s.Recent is not { Count: <= 512 } || !s.Recent.All(Color)
            || s.Favorites is not { Count: <= 512 } || !s.Favorites.All(Color))
            throw new InvalidDataException("设备、颜色、快捷键或主题设置无效。");
    }

    // 对外交换仅允许场景库和条件，绝不携带本机地址、自动启动、热键或启用开关。
    private sealed record Library(List<Profile> Profiles, string Active, List<Rule> Rules);
    private static void RequireProfiles(byte[] bytes)
    {
        using var doc = JsonDocument.Parse(bytes, new JsonDocumentOptions { MaxDepth = 16 });
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("Profiles", out var profiles)
            || profiles.ValueKind != JsonValueKind.Array || !root.TryGetProperty("Active", out _)
            || !root.TryGetProperty("Rules", out var rules) || rules.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("不是 ZCooler 2.x 场景库。");
        foreach (var p in profiles.EnumerateArray())
            if(p.ValueKind==JsonValueKind.Object && p.TryGetProperty("Prediction",out _))
                CheckFields(p,"Name","Fan","Speed","Curve","Light","Color","Prediction");
            else CheckFields(p, "Name", "Fan", "Speed", "Curve", "Light", "Color");
        foreach (var r in rules.EnumerateArray())
            CheckFields(r, "Profile", "Kind", "Value", "Priority", "Enabled");
    }

    private static void CheckFields(JsonElement item, params string[] fields)
    {
        if (item.ValueKind != JsonValueKind.Object || fields.Any(f => !item.TryGetProperty(f, out _))
            || item.EnumerateObject().Count() != fields.Length) throw new InvalidDataException("场景或规则字段缺失或重复。");
    }

    public static Settings Import(string path)
    {
        var bytes = Read(path);
        RequireProfiles(bytes);
        var data = JsonSerializer.Deserialize<Library>(bytes, Json) ?? throw new InvalidDataException("空场景库");
        var s = new Settings { Profiles = data.Profiles, Active = data.Active, Rules = data.Rules };
        Validate(s);
        return s;
    }

    public static void Export(Settings value, string path)
    {
        Validate(value);
        WriteAtomic(Path.GetFullPath(path), JsonSerializer.SerializeToUtf8Bytes(new Library(value.Profiles, value.Active, value.Rules), Json), null);
    }

    public void Save(Settings value)
    {
        // 在调用线程生成一致的快照，磁盘 IO 交给后台单写者；退出时冲刷最后一份。
        try
        {
            Validate(value);
            if (!queue.Writer.TryWrite(JsonSerializer.SerializeToUtf8Bytes(value, Json))) throw new ObjectDisposedException(nameof(Store));
        }
        catch (Exception e) when (Recoverable(e)) { Report(e); }
    }

    private void Report(Exception e)
    {
        message = "配置未保存：" + e.Message;
        Trace.TraceError(message);
    }

    private async Task Persist()
    {
        while (await queue.Reader.WaitToReadAsync().ConfigureAwait(false))
        {
            if (!queue.Reader.Completion.IsCompleted) await Task.Delay(350).ConfigureAwait(false);
            if (!queue.Reader.TryRead(out var bytes)) continue;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                // 修复损坏的主文件时不能用坏数据覆盖唯一的健康备份。
                WriteAtomic(path, bytes, preserveBackup ? path + ".damaged" : path + ".bak");
                preserveBackup = false;
            }
            catch (Exception ex) when (Recoverable(ex)) { Report(ex); }
        }
    }

    private static void WriteAtomic(string target, byte[] bytes, string? backup)
    {
        string temp = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(bytes);
                file.Flush(true);
            }
            if (File.Exists(target)) File.Replace(temp, target, backup);
            else File.Move(temp, target);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        await worker.ConfigureAwait(false);
    }
}
