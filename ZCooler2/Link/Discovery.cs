using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Ports;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;

namespace ZCooler;

public sealed partial class LinkManager
{
    internal static ulong Address(string id)
    {
        string normalized = id.Trim().Replace(":", "").Replace("-", "");
        if (normalized.Length != 12 || !ulong.TryParse(normalized, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out var result) || result == 0)
            throw new ArgumentException("蓝牙地址无效，请重新搜索设备");
        return result;
    }
    public async Task ForgetAsync(string id)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        timeout.CancelAfter(15000);
        using var device = await BluetoothDevice.FromBluetoothAddressAsync(Address(id)).AsTask(timeout.Token);
        if (device == null) throw new IOException("找不到该设备，请到 Windows 设置确认是否仍有配对");
        if (!device.DeviceInformation.Pairing.IsPaired) return;
        var result = await device.DeviceInformation.Pairing.UnpairAsync().AsTask(timeout.Token);
        if (result.Status is not (DeviceUnpairingResultStatus.Unpaired or DeviceUnpairingResultStatus.AlreadyUnpaired))
            throw new IOException("解除配对失败：" + result.Status);
        DevicesChanged?.Invoke();
    }
    public async Task<List<Device>> DiscoverAsync(bool com, CancellationToken token)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token);
        token = linked.Token;
        token.ThrowIfCancellationRequested();
        if (com) return await Task.Run(() => SerialPort.GetPortNames().OrderBy(x => x).Select(x => new Device(x, x, true)).ToList(), token);
        if (radio?.State is RadioState.Disabled or RadioState.Off) throw new IOException(RadioStateText);
        // 枚举经典蓝牙 AEP，包含未配对的设备。仅用户搜索期间主动扫描，绝不逐个打开设备。
        const string query = "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\"";
        const string addressKey = "System.Devices.Aep.DeviceAddress";
        var watcher = DeviceInformation.CreateWatcher(query, new[] { addressKey, "System.Devices.Aep.IsPaired", "System.Devices.Aep.IsConnected" }, DeviceInformationKind.AssociationEndpoint);
        var items = new Dictionary<string, DeviceInformation>();
        var aborted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Add(DeviceWatcher w, DeviceInformation d) { lock (items) items[d.Id] = d; }
        void Update(DeviceWatcher w, DeviceInformationUpdate d)
        { lock (items) if (items.TryGetValue(d.Id, out var item)) item.Update(d); }
        void Remove(DeviceWatcher w, DeviceInformationUpdate d) { lock (items) items.Remove(d.Id); }
        void Stop(DeviceWatcher w, object e) { if (w.Status == DeviceWatcherStatus.Aborted) aborted.TrySetResult(); }
        watcher.Added += Add;
        watcher.Updated += Update;
        watcher.Removed += Remove;
        watcher.Stopped += Stop;
        try
        {
            watcher.Start();
            if (await Task.WhenAny(Task.Delay(7000, token), aborted.Task) == aborted.Task) throw new IOException("蓝牙搜索中断，请检查适配器和权限");
            token.ThrowIfCancellationRequested();
            var found = new Dictionary<string, Device>();
            lock (items)
            {
                foreach (var item in items.Values)
                {
                    if (!item.Name.Contains("ZCooler", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!item.Properties.TryGetValue(addressKey, out var obj) || obj is not string raw) continue;
                    try
                    {
                        var key = Address(raw).ToString("X12", CultureInfo.InvariantCulture);
                        found[key] = new Device(item.Name, key, item.Pairing.IsPaired);
                    }
                    catch (ArgumentException) { /* 地址尚未就绪的发现结果不参与连接 */ }
                }
            }
            return found.Values.OrderByDescending(d => d.Paired).ThenBy(d => d.Id).ToList();
        }
        finally
        {
            if (watcher.Status is DeviceWatcherStatus.Started or DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
            watcher.Added -= Add;
            watcher.Updated -= Update;
            watcher.Removed -= Remove;
            watcher.Stopped -= Stop;
        }
    }
}
