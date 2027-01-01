using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace ZCooler;

public partial class DevicePage : UserControl
{
    private readonly Hub hub;
    private readonly Dictionary<string, Device> found = new(StringComparer.OrdinalIgnoreCase);
    private sealed record Row(string Id, string Name, string Badge, bool Pair);
    private CancellationTokenSource? scan;
    private bool busy;
    private Settings C => hub.Config;
    private string Last => C.Com ? C.Port : C.Address;
    private Row? Chosen => Choices.SelectedItem as Row;

    public DevicePage(Hub hub)
    {
        this.hub = hub;
        InitializeComponent();
        Loaded += (_, _) => { hub.Link.DevicesChanged += OnChange; Refresh(); };
        Unloaded += (_, _) => { hub.Link.DevicesChanged -= OnChange; scan?.Cancel(); };
        Reload();
    }

    private void OnChange() => Dispatcher.InvokeAsync(Refresh);

    public void Refresh()
    {
        var mode = C.Com ? "COM 兼容模式" : "RFCOMM 直连 · " + hub.Link.RadioStateText;
        State.Text = mode + "   /   " + hub.Connection;
        Target.Text = string.IsNullOrEmpty(Last) ? "尚未选择设备" : C.Com ? Last : C.Known.GetValueOrDefault(Last, "ZCooler") + "  ·  " + Last;
        Compat.IsEnabled = !busy && !hub.Connected && scan == null;
        Stop.IsEnabled = !busy;
        Join.IsEnabled = !busy && !hub.Connected && Chosen != null && scan == null;
        Search.IsEnabled = !busy;
        Editing.IsEnabled = !busy && scan == null && Chosen != null;
        Forget.IsEnabled = Chosen is {} item && C.Known.ContainsKey(item.Id) && !hub.Connected;
    }

    public void Reload()
    {
        if ((Compat.IsChecked == true) != C.Com) { scan?.Cancel(); found.Clear(); }
        Compat.IsChecked = C.Com;
        Automatic.IsChecked = C.AutoConnect;
        LimitRetries.IsChecked=C.StopAfterSix;
        Sync.IsChecked = C.SyncPower;
        Title.Text = C.Com ? "虚拟串口" : "我的设备与附近设备";
        if (scan == null) Search.Content = C.Com ? "刷新串口" : "搜索设备";
        Editing.Visibility = C.Com ? Visibility.Collapsed : Visibility.Visible;
        Hint.Text = C.Com ? "请只选择 ZCooler 的传出串口。刷新列表不会自动打开任何端口。" : "首次使用请先搜索并核对蓝牙地址，配对时按 Windows 提示操作。历史记录不代表设备在线。";
        Rebuild(Chosen?.Id ?? Last);
    }

    private void Rebuild(string preferred)
    {
        var rows = new List<Row>();
        var ids = found.Keys.AsEnumerable();
        if (!C.Com) ids = ids.Concat(C.Known.Keys);
        if (Last.Length > 0) ids = ids.Append(Last);
        foreach (var id in ids.Distinct(StringComparer.OrdinalIgnoreCase).OrderByDescending(x => x == Last).ThenBy(x => x))
        {
            found.TryGetValue(id, out var device);
            string label = C.Com ? "串口" : C.Known.GetValueOrDefault(id, device?.Name ?? "ZCooler");
            string badge = device == null ? "历史记录" : C.Com ? "可选端口" : device.Paired ? "已配对" : "附近设备";
            if (id == Last) badge = "上次选择 · " + badge;
            rows.Add(new Row(id, label, badge, !C.Com && device?.Paired == false));
        }
        Choices.ItemsSource = rows;
        Choices.SelectedItem = rows.Find(x => x.Id == preferred) ?? rows.FirstOrDefault();
        Refresh();
    }

    private void Selection(object sender, SelectionChangedEventArgs e)
    {
        if (Join == null) return;
        Alias.Text = Chosen?.Name ?? "";
        Join.Content = Chosen?.Pair == true ? "配对并连接" : "连接";
        Refresh();
    }

    private async void Scan(object sender, RoutedEventArgs e)
    {
        if (scan != null) { scan.Cancel(); return; }
        using var source = new CancellationTokenSource();
        scan = source;
        Search.Content = "取消搜索";
        Hint.Text = C.Com ? "正在枚举端口…" : "正在搜索经典蓝牙设备，请保持散热器通电。";
        Refresh();
        try
        {
            var devices = await hub.Link.DiscoverAsync(C.Com, source.Token);
            source.Token.ThrowIfCancellationRequested();
            found.Clear();
            foreach (var item in devices) found[item.Id] = item;
            Rebuild(Chosen?.Id ?? Last);
            Hint.Text = C.Com ? $"找到 {found.Count} 个串口，请只选择 ZCooler 的传出端口。" : $"发现 {found.Count} 台设备。仅连接您认识的散热器，配对时按 Windows 提示操作。";
        }
        catch (OperationCanceledException) { Hint.Text = "搜索已取消"; }
        catch (Exception ex) { Hint.Text = "搜索失败：" + ex.Message; }
        finally { scan = null; Search.Content = C.Com ? "刷新串口" : "搜索设备"; Refresh(); }
    }

    private async Task Run(Func<Task> action)
    {
        if (busy) return;
        busy = true;
        Refresh();
        try { await action(); }
        catch (Exception ex) { hub.Notify(ex.Message); }
        finally { busy = false; Refresh(); }
    }

    private async void Connect(object sender, RoutedEventArgs e)
    {
        if (Chosen is {} item && !hub.Connected)
            await Run(() => hub.ConnectAsync(C.Com, item.Id, item.Name));
    }
    private async void Disconnect(object sender, RoutedEventArgs e) => await Run(hub.DisconnectAsync);
    private void SetAuto(object sender, RoutedEventArgs e) => hub.SetAuto(Automatic.IsChecked == true);
    private void ChangeLimit(object sender,RoutedEventArgs e){C.StopAfterSix=LimitRetries.IsChecked==true;hub.Save();}
    private void SetSync(object sender, RoutedEventArgs e) => hub.SetSync(Sync.IsChecked == true);
    private async void SwitchMode(object sender, RoutedEventArgs e)
    {
        bool com = Compat.IsChecked == true;
        Compat.IsChecked = C.Com;
        if (hub.Connected || busy || scan != null) return;
        await Run(async () =>
        {
            await hub.DisconnectAsync(); // 同时停止可能仍在等待重试的连接任务。
            C.Com = com;
            hub.Save();
            Reload();
        });
    }
    private void SaveName(object sender, RoutedEventArgs e)
    {
        if (Chosen is not {} item || C.Com) return;
        string name = Alias.Text.Trim();
        if (name.Length == 0) { hub.Notify("请输入设备备注"); return; }
        C.Known[item.Id] = name;
        hub.Save();
        Rebuild(item.Id);
    }
    private async void Remove(object sender, RoutedEventArgs e)
    {
        if (Chosen is not {} item || C.Com || hub.Connected) return;
        var owner = Window.GetWindow(this);
        if (MessageBox.Show(owner, $"从 ZCooler 历史中移除 {item.Name}（{item.Id}）？", "忘记设备", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        bool unpair = MessageBox.Show(owner, $"是否还要解除 Windows 与 {item.Id} 的蓝牙配对？\n这会影响其他程序。选择“否”仅清除本机软件记录。", "解除系统配对", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes;
        await Run(async () =>
        {
            if (item.Id == C.Address) { await hub.DisconnectAsync(); C.Address = ""; }
            C.Known.Remove(item.Id);
            found.Remove(item.Id);
            hub.Save();
            Rebuild(Last);
            if (unpair) await hub.Link.ForgetAsync(item.Id);
        });
    }
}
