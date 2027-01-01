using System;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace ZCooler;

public partial class DiagnosticsPage : UserControl
{
    readonly Hub hub;
    string[] shown=[];
    public DiagnosticsPage(Hub hub)
    {
        this.hub=hub;
        InitializeComponent();
        Refresh();
    }

    public void Refresh()
    {
        Link.Text=(hub.Config.Com?"COM 兼容":"RFCOMM 直连")+"    /    "+hub.Connection;
        var target=hub.Config.Com ? hub.Config.Port : hub.Config.Address;
        Endpoint.Text=string.IsNullOrWhiteSpace(target) ? "尚未指定" : target;
        Duration.Text="—";
        if (hub.Connected && hub.ConnectedAt is DateTime connected)
        {
            var span=DateTime.Now-connected;
            if (span>=TimeSpan.Zero) Duration.Text=$"{(long)span.TotalHours:00}:{span.Minutes:00}:{span.Seconds:00}";
        }
        Attempts.Text=hub.Reconnects.ToString();
        SensorInfo.Text=string.IsNullOrWhiteSpace(hub.Sensors) ? "暂无传感器信息" : hub.Sensors;
        SensorWarning.Visibility=hub.Fault ? Visibility.Visible : Visibility.Collapsed;
        TracePackets.IsChecked=hub.Config.Trace;
        if (Paused.IsChecked==true) return;
        var logs=hub.Logs;
        if (ReferenceEquals(logs,shown)) return;
        shown=logs;
        Rows.ItemsSource=logs;
        if (logs.Length>0) Rows.ScrollIntoView(logs[^1]);
    }

    void TraceClick(object sender,RoutedEventArgs e)
    {
        hub.Config.Trace=TracePackets.IsChecked==true;
        hub.Save();
    }

    async void ExportReport(object sender,RoutedEventArgs e)
    {
        var dlg=new SaveFileDialog { FileName=$"ZCooler-诊断-{DateTime.Now:yyyyMMdd-HHmmss}.txt", Filter="文本文件|*.txt" };
        if (dlg.ShowDialog(Window.GetWindow(this))!=true) return;
        try
        {
            Refresh();
            var report=new StringBuilder().AppendLine($"ZCooler 2.1    {DateTime.Now:O}")
                .AppendLine(Link.Text).AppendLine($"目标：{Endpoint.Text}    时长：{Duration.Text}    重连：{Attempts.Text}")
                .AppendLine().AppendLine("[硬件与传感器]").AppendLine(SensorInfo.Text)
                .AppendLine($"温度异常：{hub.Fault}").AppendLine().AppendLine("[运行日志]");
            foreach (var log in hub.Logs) report.AppendLine(log);
            await File.WriteAllTextAsync(dlg.FileName,report.ToString(),new UTF8Encoding(true));
            hub.Notify("诊断报告已导出");
        }
        catch(Exception ex) { hub.Notify("导出失败："+ex.Message); }
    }
}
