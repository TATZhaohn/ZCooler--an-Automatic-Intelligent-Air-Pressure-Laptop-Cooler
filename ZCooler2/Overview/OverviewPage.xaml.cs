using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ZCooler;

public partial class OverviewPage : UserControl
{
    readonly Hub hub;
    readonly int[] minutes = [1,5,15,30];
    Sample[] selected = [];
    Sample? plotted;
    int plottedRange=-1;
    int activeMode = -1;

    public OverviewPage(Hub hub)
    {
        this.hub = hub;
        InitializeComponent();
        Plot.HoverChanged = text => Hover.Text = text;
        Watts.HoverChanged = text => WattsHover.Text = text;
        Plot.Peer=Watts; Watts.Peer=Plot;
        Refresh();
    }

    static string F(double? value, string unit="°C") => value is double v && double.IsFinite(v) ? $"{v:F1} {unit}" : "暂无数据";

    public void Refresh()
    {
        var latest = hub.Latest;
        var peaks = hub.Peaks;
        double? cpu = latest?.Cpu, gpu = latest?.Gpu;
        CpuTemp.Text = F(cpu);
        GpuTemp.Text = F(gpu);
        CpuPower.Text = "功耗  " + F(latest?.CpuW,"W");
        GpuPower.Text = "功耗  " + F(latest?.GpuW,"W");
        CpuPeak.Text = $"峰值  {F(peaks.Cpu)} · {F(peaks.CpuW,"W")}";
        GpuPeak.Text = $"峰值  {F(peaks.Gpu)} · {F(peaks.GpuW,"W")}";
        ControlTemp.Text = F(hub.Temperature);
        ControlSource.Text = hub.Fault ? "测温异常 · 请检查传感器" :
            cpu == null && gpu == null ? "等待有效温度" : cpu == null ? "仅 GPU 可用" : gpu == null ? "仅 CPU 可用" :
            cpu == gpu ? "CPU 与 GPU 同温" : cpu > gpu ? "CPU 较高" : "GPU 较高";
        if(hub.Connected && hub.Power && Forecast.Eligible(hub.Current) && !hub.Fault && (cpu!=null || gpu!=null))
            ControlSource.Text=$"实测 {Math.Max(cpu??0,gpu??0):F1}°C · 预测补偿 +{hub.PredictionExtra:F1}°C";
        PwmValue.Text = !hub.Connected ? "设备未连接" : hub.Pwm is int pwm ? $"目标 PWM  {pwm}%" : "目标 PWM  —";
        PowerSwitch.Content = hub.Power ? "总开关 · 已开启" : "总开关 · 已关闭";
        var profile = hub.Current;
        Status.Text = $"{profile.Name}    /    {hub.Connection}";
        if (activeMode != profile.Fan)
        {
            activeMode = profile.Fan;
            for (int i=0; i<Modes.Children.Count; i++)
            {
                var button=(Button)Modes.Children[i];
                if (i == activeMode) button.SetResourceReference(StyleProperty,"Primary");
                else button.ClearValue(StyleProperty);
            }
        }
        if(ReferenceEquals(plotted,latest) && plottedRange==Range.SelectedIndex)return;
        plotted=latest;plottedRange=Range.SelectedIndex;
        var data=hub.History;
        DrawTrends(data,DateTime.Now);
    }
    internal void DrawTrends(Sample[] data,DateTime end)
    {
        var start = end.AddMinutes(-minutes[Math.Max(0,Range.SelectedIndex)]);
        selected = data.Where(s => s.Time >= start && s.Time <= end).ToArray();
        Plot.Update(selected,start,end,false);
        Watts.Update(selected,start,end,true);
        CpuStats.Text = Stats("CPU",true,false);
        GpuStats.Text = Stats("GPU",false,false);
        CpuWatts.Text = Stats("CPU",true,true);
        GpuWatts.Text = Stats("GPU",false,true);
    }

    string Stats(string label, bool cpu, bool power)
    {
        double min=double.PositiveInfinity, max=double.NegativeInfinity, total=0;
        int count=0;
        foreach (var sample in selected)
        {
            if (TrendPlot.Value(sample,cpu,power) is not double value) continue;
            min=Math.Min(min,value); max=Math.Max(max,value); total+=value; count++;
        }
        if (count==0) return $"{label}    所选时段暂无数据";
        string unit = power ? "W" : "°C";
        return $"{label}    最低  {F(min,unit)}      平均  {F(total/count,unit)}      最高  {F(max,unit)}";
    }

    void SelectTrend(object sender,SelectionChangedEventArgs e) { if (Plot != null) Refresh(); }
    void PowerClick(object sender,RoutedEventArgs e) { hub.TogglePower(); Refresh(); }
    void ResetClick(object sender,RoutedEventArgs e) => ClearTrends();
    internal void ClearTrends()
    {
        hub.ClearTrends();plottedRange=-1;Refresh();
    }
    void ModeClick(object sender,RoutedEventArgs e)
    {
        if (e.OriginalSource is not Button b || Modes.Children.IndexOf(b) is not (>=0 and <=4)) return;
        var next=hub.Current.Copy();
        next.Fan=Modes.Children.IndexOf(b);
        hub.Apply(next);
        Refresh();
    }

    async void Export(object sender,RoutedEventArgs e)
    {
        // 固定点击时的时间范围；保存对话框开启期间仍会继续采样。
        var snapshot = selected;
        if (snapshot.Length==0) { hub.Notify("所选时段暂无样本"); return; }
        var dlg = new SaveFileDialog { FileName=$"ZCooler-{DateTime.Now:yyyyMMdd-HHmmss}.csv", Filter="CSV 表格|*.csv" };
        if (dlg.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var csv = new StringBuilder("时间,CPU 温度 (°C),GPU 温度 (°C),CPU 功耗 (W),GPU 功耗 (W)\r\n");
            foreach (var s in snapshot)
                csv.AppendLine(FormattableString.Invariant($"{s.Time:yyyy-MM-dd HH:mm:ss.fff},{s.Cpu:F2},{s.Gpu:F2},{s.CpuW:F2},{s.GpuW:F2}"));
            await File.WriteAllTextAsync(dlg.FileName,csv.ToString(),new UTF8Encoding(true));
            hub.Notify($"已导出 {snapshot.Length} 条记录");
        }
        catch (Exception ex) { hub.Notify("导出失败："+ex.Message); }
    }
}
