using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace ZCooler;

public sealed partial class LinkManager : IAsyncDisposable
{
    private readonly SemaphoreSlim lifecycle = new(1, 1);
    private readonly object gate = new();
    private readonly CancellationTokenSource lifetime = new();
    private CancellationTokenSource? operation, attempt;
    private Task runner = Task.CompletedTask;
    private Session? current;
    private volatile bool automatic, disposed, comMode;
    private volatile bool suspended;
    public volatile bool StopAfterSix=true;
    private readonly SemaphoreSlim wake = new(0, 1);
    private Radio? radio;
    public bool Connected { get { lock (gate) return current != null; } }
    public event Action<Status>? Received;
    public event Action<string>? Changed;
    public event Action<string>? Trace;
    public event Action? DevicesChanged;
    private readonly Task observe;
    public LinkManager()
    {
        SystemEvents.PowerModeChanged += PowerChanged;
        observe = Task.Run(ObserveRadioAsync);
    }
    private void Wake()
    {
        lock (gate) if (wake.CurrentCount == 0) wake.Release();
    }
    private void PowerChanged(object sender, PowerModeChangedEventArgs args)
    {
        if (args.Mode == PowerModes.Suspend) suspended = true;
        else if (args.Mode == PowerModes.Resume)
        {
            suspended = false;
            // 旧套接字在睡眠期间可能已失效；只对已启用自动恢复的连接重新建链。
            lock (gate) if (automatic) attempt?.Cancel();
            Wake();
        }
    }
    private async Task ObserveRadioAsync()
    {
        try
        {
            var adapter = await BluetoothAdapter.GetDefaultAsync().AsTask(lifetime.Token);
            if (adapter == null) return;
            radio = await adapter.GetRadioAsync().AsTask(lifetime.Token);
            if (radio != null) radio.StateChanged += RadioChanged;
            DevicesChanged?.Invoke();
        }
        catch (Exception ex) { if (!disposed) Trace?.Invoke("无法查询蓝牙适配器：" + ex.Message); }
    }
    public string RadioStateText => radio?.State switch
    {
        RadioState.On => "蓝牙已开启", RadioState.Off => "蓝牙已关闭", RadioState.Disabled => "蓝牙已禁用", _ => "蓝牙状态未知"
    };
    private void RadioChanged(Radio sender, object args)
    {
        if (!comMode && sender.State is RadioState.Off or RadioState.Disabled)
            lock (gate) attempt?.Cancel();
        if (sender.State == RadioState.On) Wake();
        DevicesChanged?.Invoke();
    }
    public void SetAuto(bool auto)
    {
        lock (gate)
        {
            automatic = auto;
            if (!auto && current == null) operation?.Cancel();
        }
    }
    public async Task ConnectAsync(bool com, string id, bool auto, bool allowPair = true)
    {
        await lifecycle.WaitAsync();
        try
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            await StopAsync();
            lock (gate)
            {
                automatic = auto; comMode = com;
                operation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                var token = operation.Token;
                wake.Wait(0);
                runner = Task.Run(() => RunAsync(com, id.Trim(), allowPair, token));
            }
        }
        finally { lifecycle.Release(); }
    }
    private async Task StopAsync()
    {
        lock (gate) { current = null; operation?.Cancel(); }
        try { await runner; } catch (OperationCanceledException) { }
        lock (gate) { operation?.Dispose(); operation = null; }
    }
    public async Task DisconnectAsync()
    {
        await lifecycle.WaitAsync();
        try { await StopAsync(); Changed?.Invoke("已断开"); }
        finally { lifecycle.Release(); }
    }
    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        SystemEvents.PowerModeChanged -= PowerChanged;
        lifetime.Cancel();
        await DisconnectAsync();
        await observe;
        if (radio != null) radio.StateChanged -= RadioChanged;
        lifetime.Dispose();
    }
    private async Task RunAsync(bool com, string id, bool allowPair, CancellationToken stop)
    {
        var retries=new RetryPolicy();
        bool first = true;
        while (!stop.IsCancellationRequested)
        {
            using var session = new Session();
            using var round = CancellationTokenSource.CreateLinkedTokenSource(stop);
            lock (gate) attempt = round;
            string reason;
            try
            {
                Changed?.Invoke((first ? "正在连接 · " : "正在重连 · ") + id);
                if (suspended) throw new IOException("等待系统唤醒");
                if (!com && radio?.State is RadioState.Disabled or RadioState.Off) throw new IOException(RadioStateText);
                using IDeviceTransport channel = com ? new ComTransport() : new RfcommTransport(() => DevicesChanged?.Invoke());
                round.CancelAfter(TimeSpan.FromSeconds(com ? 12 : first ? 60 : 18));
                await channel.OpenAsync(id, first && allowPair, round.Token);
                round.CancelAfter(TimeSpan.FromSeconds(6));
                Changed?.Invoke("正在验证设备 · " + id);
                await ExchangeAsync(channel, session, round, id);
                reason = "连接已结束";
            }
            catch (PairingException ex) { Changed?.Invoke(ex.Message); return; }
            catch (OperationCanceledException) { reason = session.Verified ? "连接中断" : "连接或等待 921 状态帧超时"; }
            catch (UnauthorizedAccessException) { reason = "访问被拒绝，请检查设备权限或端口占用"; }
            catch (Exception ex) { reason = ex.Message; }
            finally { lock (gate) { current = null; attempt = null; } }
            if (stop.IsCancellationRequested) return;
            first = false;
            Trace?.Invoke(reason);
            if (!automatic) { Changed?.Invoke("未连接 · " + reason); return; }
            if(retries.Next(session.Verified,StopAfterSix) is not int delay)
            {
                Changed?.Invoke("未连接 · 连续失败 6 次，已停止重试，请手动连接");return;
            }
            string count=retries.Failures is >0 and <6 ? $"失败 {retries.Failures} 次 · " : "";
            Changed?.Invoke($"{reason} · {count}{delay} 秒后重连");
            await wake.WaitAsync(TimeSpan.FromSeconds(delay), stop);
        }
    }
    private async Task ExchangeAsync(IDeviceTransport transport, Session session, CancellationTokenSource round, string id)
    {
        var token = round.Token;
        var receive = ReadFramesAsync(transport, session, round, id);
        var send = WriteFramesAsync(transport, session, token);
        try { await await Task.WhenAny(receive, send); }
        finally
        {
            lock (gate) current = null;
            round.Cancel();
            try { await Task.WhenAll(receive, send); } catch (Exception ex) when (ex is not OutOfMemoryException) { Trace?.Invoke("结束通信：" + ex.Message); }
        }
    }
    private async Task ReadFramesAsync(IDeviceTransport transport, Session session, CancellationTokenSource round, string id)
    {
        var bytes = new byte[256];
        var frames = new StatusFrames();
        while (true)
        {
            var n = await transport.ReadAsync(bytes, round.Token);
            if (n == 0) throw new EndOfStreamException("设备已断开");
            for (int i = 0; i < n; i++)
            {
                string? line = frames.Push(bytes[i]);
                if (line == null || !Protocol.TryParse(line, out var status)) continue;
                bool initial = !session.Verified;
                lock (gate)
                {
                    round.Token.ThrowIfCancellationRequested();
                    if (initial)
                    {
                        round.CancelAfter(Timeout.Infinite);
                        session.Verified = true;
                        current = session;
                    }
                    else session.Settings = null; // 实体操作优先，丢弃还未发出的旧设置。
                }
                Trace?.Invoke("← " + line);
                Received?.Invoke(status);
                if (initial) Changed?.Invoke("已连接 · " + id);
            }
        }
    }
    public void Send(string packet)
    {
        bool temperature = packet.Length == 7 && packet.StartsWith("TATZ", StringComparison.Ordinal);
        if ((!temperature && (packet.Length != 44 || !packet.StartsWith("0921", StringComparison.Ordinal))) || packet.AsSpan(4).ContainsAnyExceptInRange('0', '9'))
            throw new ArgumentException("拒绝无效的 ZCooler 数据包", nameof(packet));
        lock (gate)
        {
            if (current == null) return;
            if (temperature) current.Temperature = packet;
            else current.Settings = packet;
            if (current.Pending.CurrentCount == 0) current.Pending.Release();
        }
    }
    private async Task WriteFramesAsync(IDeviceTransport transport, Session session, CancellationToken token)
    {
        // 每类仅保留最新值，避免滑块拖动产生积压；新会话绝不复用旧队列。
        bool lastWasSettings = false;
        while (true)
        {
            await session.Pending.WaitAsync(token);
            string? packet;
            lock (gate)
            {
                if (session.Settings != null && (!lastWasSettings || session.Temperature == null))
                { packet = session.Settings; session.Settings = null; lastWasSettings = true; }
                else { packet = session.Temperature; session.Temperature = null; lastWasSettings = false; }
                if ((session.Settings != null || session.Temperature != null) && session.Pending.CurrentCount == 0) session.Pending.Release();
            }
            if (packet == null) continue;
            token.ThrowIfCancellationRequested();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(3000);
            await transport.WriteAsync(Encoding.ASCII.GetBytes(packet + "\r\n"), timeout.Token);
            Trace?.Invoke("→ " + packet);
            await Task.Delay(60, token);
        }
    }
    private sealed class Session : IDisposable
    {
        internal bool Verified;
        internal string? Settings, Temperature;
        internal readonly SemaphoreSlim Pending = new(0, 1);
        public void Dispose() => Pending.Dispose();
    }
}
