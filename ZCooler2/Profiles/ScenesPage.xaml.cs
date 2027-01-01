using Microsoft.Win32;
using System;
using System.Linq;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;

namespace ZCooler;

public partial class ScenesPage : UserControl
{
    private readonly Hub hub;
    private Settings Config => hub.Config;
    private static readonly string[] Fans = ["自动", "安静", "性能", "狂暴", "关闭"];
    private static readonly string[] Strategies = ["经典温控", "智能预测（保守）", "智能预测（均衡）", "智能预测（积极）"];
    private static readonly string[] Lights = ["RGB 循环", "RGB 流水", "温度色", "单色", "关闭"];

    public ScenesPage(Hub hub)
    {
        this.hub = hub;
        InitializeComponent();
        Power.ItemsSource = new[] { "接通交流电", "使用电池" };
        Power.SelectedIndex = 0;
        Kind.ItemsSource = new[] { "应用程序", "电源", "时间段" };
        Kind.SelectedIndex = 0;
        IsVisibleChanged += (_, _) => { if (IsVisible) Reload(); };
        Reload();
    }

    private static Button ActionButton(string title, Action action)
    {
        var button = new Button { Content = title, Margin = new Thickness(7,0,0,0), VerticalAlignment = VerticalAlignment.Center };
        button.Click += (_, _) => action();
        DockPanel.SetDock(button, Dock.Right);
        return button;
    }

    private static TextBlock Label(string text, string color = "Text")
    {
        var label = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        label.SetResourceReference(TextBlock.ForegroundProperty, color);
        return label;
    }

    public void Reload()
    {
        string? selected = Target.SelectedItem as string;
        Target.ItemsSource = Config.Profiles.Select(p => p.Name).ToArray();
        Target.SelectedItem = Config.Profiles.Any(p => p.Name == selected) ? selected : Config.Active;
        Auto.IsChecked = Config.AutoScenes;
        Resume.Visibility = Config.AutoScenes && hub.Paused ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = $"使用中：{hub.Current.Name}    /    手动场景：{Config.Active}";
        ProfilesList.Children.Clear();
        foreach (var p in Config.Profiles)
        {
            bool current = p.Name == hub.Current.Name;
            var row = new DockPanel();
            var remove = ActionButton("删除", () => Remove(p));
            remove.IsEnabled = !current && p.Name != Config.Active;
            if (!remove.IsEnabled) remove.ToolTip = "先应用其他场景再删除";
            row.Children.Add(remove);
            row.Children.Add(ActionButton("改名", () => Rename(p)));
            row.Children.Add(ActionButton("应用", () => { hub.Select(p.Name); Reload(); }));
            var info = new StackPanel();
            info.Children.Add(Label((current ? "●  " : "") + p.Name, current ? "Accent" : "Text"));
            string rate = p.Fan is >= 1 and <= 3 ? $" × {p.Speed}%" : "";
            string strategy = p.Fan == 0 ? $"       温控 · {Strategies[p.Prediction]}" : "";
            var detail = Label($"风扇 · {Fans[p.Fan]}{rate}{strategy}       灯光 · {Lights[p.Light]}", "Muted");
            if (p.Fan == 0 && p.Prediction > 0 && !Forecast.Eligible(p))
                detail.ToolTip = "已保存预测策略，但曲线包含升温降速档位，实际使用经典温控。";
            detail.Margin = new Thickness(0,4,0,0);
            info.Children.Add(detail);
            row.Children.Add(info);
            var card = new Border { Child = row, Margin = new Thickness(0,7,0,0), Padding = new Thickness(14,10,12,10), CornerRadius = new CornerRadius(9) };
            card.SetResourceReference(Border.BackgroundProperty, "Soft");
            ProfilesList.Children.Add(card);
        }
        RulesList.Children.Clear();
        if (Config.Rules.Count == 0) RulesList.Children.Add(Label("尚未添加规则。", "Muted"));
        foreach (var rule in Config.Rules.OrderByDescending(r => r.Priority))
        {
            var row = new DockPanel { Margin = new Thickness(0,0,0,8) };
            row.Children.Add(ActionButton("移除", () => { Config.Rules.Remove(rule); Commit(); }));
            var toggle = new CheckBox { IsChecked = rule.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "启用此规则" };
            toggle.Click += (_, _) => { rule.Enabled = toggle.IsChecked == true; hub.Save(); };
            row.Children.Add(toggle);
            string trigger = rule.Kind switch
            {
                "Power" => rule.Value == "AC" ? "接通交流电" : "使用电池",
                "Time" => "时段  " + rule.Value,
                _ => "进程  " + rule.Value
            };
            row.Children.Add(Label($"  {rule.Priority:D3}     {trigger}   →   {rule.Profile}"));
            RulesList.Children.Add(row);
        }
    }

    private void Commit() { hub.Save(); Reload(); }
    private bool Confirm(string prompt) => MessageBox.Show(Window.GetWindow(this), prompt, "ZCooler · 场景", MessageBoxButton.YesNo,
        MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private bool Unique(out string name)
    {
        var text = name = NewName.Text.Trim();
        if (Store.Name(text) && !Config.Profiles.Any(p => p.Name.Equals(text, StringComparison.OrdinalIgnoreCase))) return true;
        hub.Notify("请在场景名称栏输入未使用的名称，最长 32 字。");
        NewName.Focus();
        return false;
    }

    private void Create(object sender, RoutedEventArgs e) => Add(new Profile());
    private void Duplicate(object sender, RoutedEventArgs e) => Add(hub.Current.Copy());
    private void Add(Profile p)
    {
        if (Config.Profiles.Count >= 100) { hub.Notify("最多保存 100 个场景。"); return; }
        if (!Unique(out string name)) return;
        p.Name = name;
        Config.Profiles.Add(p);
        NewName.Clear();
        Commit();
        Target.SelectedItem = name;
    }

    private void Rename(Profile p)
    {
        if (!Unique(out string name)) return;
        if (Config.Active == p.Name) Config.Active = name;
        foreach (var rule in Config.Rules.Where(r => r.Profile == p.Name)) rule.Profile = name;
        p.Name = name;
        NewName.Clear();
        Commit();
    }

    private void Remove(Profile p)
    {
        if (p.Name == Config.Active || p.Name == hub.Current.Name || !Confirm($"删除「{p.Name}」以及关联的全部规则？")) return;
        Config.Rules.RemoveAll(r => r.Profile == p.Name);
        Config.Profiles.Remove(p);
        Commit();
    }

    private void ToggleAuto(object sender, RoutedEventArgs e)
    {
        Config.AutoScenes = Auto.IsChecked == true;
        hub.ResumeScenes();
        Commit();
    }
    private void ResumeAuto(object sender, RoutedEventArgs e) { hub.ResumeScenes(); Reload(); }
    private void KindChanged(object sender, SelectionChangedEventArgs e)
    {
        bool power = Kind.SelectedIndex == 1;
        Power.Visibility = power ? Visibility.Visible : Visibility.Collapsed;
        Condition.Visibility = power ? Visibility.Collapsed : Visibility.Visible;
        Condition.Text = Kind.SelectedIndex == 2 ? "23:00-07:00" : "";
        Hint.Text = Kind.SelectedIndex switch
        {
            1 => "根据电脑当前供电状态切换。优先级范围 0–999。",
            2 => "本地时间 HH:mm-HH:mm，支持跨夜，不含结束时刻。优先级范围 0–999。",
            _ => "输入进程名称，例如 game.exe，不含目录。优先级范围 0–999。"
        };
    }
    private void AddRule(object sender, RoutedEventArgs e)
    {
        if (Config.Rules.Count >= 256) { hub.Notify("最多保存 256 条规则。"); return; }
        if (Target.SelectedItem is not string name || !int.TryParse(Priority.Text, out int rank))
        { hub.Notify("请选择场景并输入优先级。"); return; }
        var rule = new Rule
        {
            Profile = name, Priority = rank,
            Kind = Kind.SelectedIndex switch { 1 => "Power", 2 => "Time", _ => "Process" },
            Value = Kind.SelectedIndex == 1 ? (Power.SelectedIndex == 0 ? "AC" : "Battery") : Condition.Text.Trim()
        };
        if (!Scenes.Valid(rule)) { hub.Notify("请检查匹配条件和优先级。" ); return; }
        Config.Rules.Add(rule);
        Commit();
    }

    private void ImportLibrary(object sender, RoutedEventArgs e)
    {
        var file = new OpenFileDialog { Filter = "场景库 (*.json)|*.json" };
        if (file.ShowDialog(Window.GetWindow(this)) != true) return;
        try
        {
            var library = Store.Import(file.FileName);
            if (!Confirm($"替换现有场景库并应用「{library.Active}」？\n导入 {library.Profiles.Count} 个场景、{library.Rules.Count} 条规则。自动切换将关闭，设备和本机偏好不变。")) return;
            var next = JsonSerializer.Deserialize<Settings>(JsonSerializer.SerializeToUtf8Bytes(Config))!;
            next.Profiles = library.Profiles;
            next.Active = library.Active;
            next.Rules = library.Rules;
            next.AutoScenes = false;
            hub.Replace(next);
            Reload();
            hub.Notify("场景库已导入。请检查规则后再启用自动切换。");
        }
        catch (Exception ex) { hub.Notify("导入失败：" + ex.Message); }
    }

    private void ExportLibrary(object sender, RoutedEventArgs e)
    {
        var file = new SaveFileDialog { Filter = "场景库 (*.json)|*.json", FileName = "ZCooler-Scenes.json" };
        if (file.ShowDialog(Window.GetWindow(this)) != true) return;
        try { Store.Export(Config, file.FileName); hub.Notify("已导出场景和规则，不含设备地址等本机设置。"); }
        catch (Exception ex) { hub.Notify("导出失败：" + ex.Message); }
    }
}
