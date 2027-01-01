using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace ZCooler;

public partial class SettingsPage : UserControl
{
    private readonly Hub hub;
    public SettingsPage(Hub hub)
    {
        this.hub = hub;
        InitializeComponent();
        Reload();
    }
    public void Reload()
    {
        var c = hub.Config;
        Appearance.SelectedIndex = c.Theme;
        LogoStyle.SelectedIndex=c.LogoSync?1:0;
        GrayOffline.IsChecked=c.LogoGrayOffline;
        Interval.SelectedIndex = (c.SampleIntervalMs-1000)/500;
        Startup.IsChecked = c.RunAtStartup;
        HiddenStart.IsChecked = c.StartMinimized;
        Tray.IsChecked = c.MinimizeToTray;
        Alerts.IsChecked = c.Notifications;
        FanKey.Text = c.Keys[0];
        PowerKey.Text = c.Keys[1];
        LightKey.Text = c.Keys[2];
    }
    private void OpenLink(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url }) return;
        try
        {
            using var browser = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) { hub.Notify("无法打开浏览器：" + ex.Message); }
    }
    internal void Apply()
    {
        string[] keys = [FanKey.Text.Trim(), PowerKey.Text.Trim(), LightKey.Text.Trim()];
        var assigned = new HashSet<(Key, ModifierKeys)>();
        var converter = new KeyGestureConverter();
        foreach (string text in keys)
        {
            if (text.Length == 0) continue;
            try
            {
                if (text.Contains(',') || converter.ConvertFromInvariantString(text) is not KeyGesture k || k.Key == Key.None || k.Modifiers == ModifierKeys.None)
                {
                    hub.Notify("请使用带修饰键的组合，例如 Ctrl+Alt+F");
                    return;
                }
                if (!assigned.Add((k.Key, k.Modifiers))) { hub.Notify("同一快捷键不能分配给多个操作"); return; }
            }
            catch (Exception) { hub.Notify("无法识别快捷键：" + text); return; }
        }
        var c = hub.Config;
        c.Theme = Appearance.SelectedIndex;
        c.LogoSync=LogoStyle.SelectedIndex==1;
        c.LogoGrayOffline=GrayOffline.IsChecked==true;
        c.SampleIntervalMs = 1000+500*Interval.SelectedIndex;
        c.RunAtStartup = Startup.IsChecked == true;
        c.StartMinimized = HiddenStart.IsChecked == true;
        c.MinimizeToTray = Tray.IsChecked == true;
        c.Notifications = Alerts.IsChecked == true;
        c.Keys = keys;
        hub.Configure();
    }
}
