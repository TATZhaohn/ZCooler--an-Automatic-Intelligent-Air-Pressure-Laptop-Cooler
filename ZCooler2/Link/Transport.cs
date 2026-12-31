using System;
using System.IO;
using System.IO.Ports;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.Rfcomm;
using Windows.Devices.Enumeration;
using Windows.Networking.Sockets;
using Windows.Storage.Streams;

namespace ZCooler;

// 只负责字节传输；连接验证、分帧与收发顺序在上层处理。
internal interface IDeviceTransport : IDisposable
{
    Task OpenAsync(string id, bool allowPair, CancellationToken token);
    Task<int> ReadAsync(byte[] buffer, CancellationToken token);
    Task WriteAsync(byte[] data, CancellationToken token);
}

internal sealed class ComTransport : IDeviceTransport
{
    private readonly SerialPort port = new() { BaudRate = 115200, ReadTimeout = 500, WriteTimeout = 1500 };
    private static readonly SemaphoreSlim opening = new(1, 1);
    public async Task OpenAsync(string id, bool allowPair, CancellationToken token)
    {
        if (!id.StartsWith("COM", StringComparison.OrdinalIgnoreCase) || !uint.TryParse(id.AsSpan(3), out var number) || number == 0)
            throw new ArgumentException("请选择有效 COM 端口");
        port.PortName = "COM" + number;
        // Win32 串口驱动 Open 可能阻塞，不能让其阻塞 UI 或产生多个并发打开操作。
        await opening.WaitAsync(token);
        var pending = Task.Run(() =>
        {
            try { token.ThrowIfCancellationRequested(); port.Open(); }
            finally { opening.Release(); }
        });
        try { await pending.WaitAsync(token); }
        catch (OperationCanceledException)
        {
            _ = pending.ContinueWith(t => { _ = t.Exception; Dispose(); }, TaskScheduler.Default);
            throw;
        }
    }
    public Task<int> ReadAsync(byte[] buffer, CancellationToken token) => Task.Run(() =>
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try { return port.Read(buffer, 0, buffer.Length); }
            catch (TimeoutException) { /* 固件只在连接和实体操作时回报，静默是正常状态。 */ }
        }
    }, token);
    public Task WriteAsync(byte[] data, CancellationToken token) => Task.Run(() => port.Write(data, 0, data.Length), token);
    public void Dispose() { try { port.Dispose(); } catch (IOException) { } }
}

internal sealed class RfcommTransport(Action changed) : IDeviceTransport
{
    private BluetoothDevice? device;
    private RfcommDeviceService? service;
    private readonly StreamSocket socket = new();
    private DataReader? reader;
    private DataWriter? writer;
    private TaskCompletionSource disconnected = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void OnConnectionChanged(BluetoothDevice sender, object args)
    {
        if (sender.ConnectionStatus == BluetoothConnectionStatus.Disconnected) disconnected.TrySetResult();
        changed();
    }
    public async Task OpenAsync(string id, bool allowPair, CancellationToken token)
    {
        device = await BluetoothDevice.FromBluetoothAddressAsync(LinkManager.Address(id)).AsTask(token)
            ?? throw new IOException("设备不可用，请确认散热器已通电并重新搜索");
        if (!device.DeviceInformation.Pairing.IsPaired)
        {
            if (!allowPair || !device.DeviceInformation.Pairing.CanPair)
                throw new PairingException("请先在 Windows 蓝牙设置中配对 ZCooler");
            // 系统负责交互和用户确认，不自动接受 PIN 或确认请求。
            var pairing = device.DeviceInformation.Pairing;
            var result = await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                () => pairing.PairAsync().AsTask(token), System.Windows.Threading.DispatcherPriority.Normal, token).Task.Unwrap();
            if (result.Status is not (DevicePairingResultStatus.Paired or DevicePairingResultStatus.AlreadyPaired))
                throw new PairingException("系统配对未完成：" + result.Status);
            changed();
        }
        var services = await device.GetRfcommServicesForIdAsync(RfcommServiceId.SerialPort, BluetoothCacheMode.Uncached).AsTask(token);
        foreach (var found in services.Services)
        {
            if (service is null) service = found;
            else found.Dispose();
        }
        if (services.Error != BluetoothError.Success || service is null)
            throw new IOException($"未找到可用的 SPP 服务（{services.Error}），请确认设备型号及占用状态");
        await socket.ConnectAsync(service.ConnectionHostName, service.ConnectionServiceName).AsTask(token);
        reader = new DataReader(socket.InputStream) { InputStreamOptions = InputStreamOptions.Partial };
        writer = new DataWriter(socket.OutputStream);
        device.ConnectionStatusChanged += OnConnectionChanged;
    }
    public async Task<int> ReadAsync(byte[] buffer, CancellationToken token)
    {
        var read = reader!.LoadAsync((uint)buffer.Length).AsTask(token);
        if (await Task.WhenAny(read, disconnected.Task) != read)
        {
            _ = read.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
            throw new IOException("蓝牙设备已离线");
        }
        var n = (int)await read;
        for (var i = 0; i < n; i++) buffer[i] = reader.ReadByte();
        return n;
    }
    public async Task WriteAsync(byte[] data, CancellationToken token)
    {
        writer!.WriteBytes(data);
        if (await writer.StoreAsync().AsTask(token) != data.Length) throw new IOException("蓝牙发送不完整");
    }
    public void Dispose()
    {
        if (device != null) device.ConnectionStatusChanged -= OnConnectionChanged;
        try { socket.Dispose(); }
        finally
        {
            reader?.Dispose(); writer?.Dispose();
            service?.Dispose(); device?.Dispose();
        }
    }
}
internal sealed class PairingException(string message) : IOException(message);
