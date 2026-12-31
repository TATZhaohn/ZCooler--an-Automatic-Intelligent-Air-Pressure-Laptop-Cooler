using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;

namespace ZCooler;

// 不覆盖旧版 ZCoolerAutoStart，也不更改其他用户的登录任务。
internal static class StartupTask
{
    private const string Marker = "ZCooler / Desktop / 2";

    private static dynamic? Lookup(dynamic folder, string name)
    {
        try { return folder.GetTask(name); }
        catch (Exception e) when (e.HResult == unchecked((int)0x80070002)) { return null; }
    }

    public static void Set(bool enabled, bool minimized)
    {
        using var identity = WindowsIdentity.GetCurrent();
        var sid = identity.User?.Value ?? throw new InvalidOperationException("无法读取当前 Windows 用户");
        var name = "ZCooler2-AutoStart-" + sid;
        var type = Type.GetTypeFromProgID("Schedule.Service", true)!;
        dynamic scheduler = Activator.CreateInstance(type)!;
        try
        {
            scheduler.Connect();
            dynamic folder = scheduler.GetFolder(@"\");
            dynamic? old = Lookup(folder, name);
            if (old is not null && old.Definition.RegistrationInfo.Source != Marker)
                throw new InvalidOperationException("同名任务并非由 ZCooler 2 创建，未执行更改。");
            if (!enabled)
            {
                if (old != null) folder.DeleteTask(name, 0);
                return;
            }
            dynamic? legacy = Lookup(folder, "ZCoolerAutoStart");
            if (legacy is not null && legacy.Enabled)
                throw new InvalidOperationException("旧版登录任务 ZCoolerAutoStart 仍在启用，请先在旧版或任务计划程序中停用，避免两版抢占设备。");

            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe) || Path.GetFileName(exe).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("请通过发布版 ZCooler.exe 开启自启动。");
            dynamic task = scheduler.NewTask(0);
            task.RegistrationInfo.Description = "ZCooler 2 · 登录后启动散热控制";
            task.RegistrationInfo.Source = Marker;
            task.Principal.UserId = sid;
            task.Principal.LogonType = 3; // TASK_LOGON_INTERACTIVE_TOKEN
            task.Principal.RunLevel = new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator) ? 1 : 0;
            task.Settings.DisallowStartIfOnBatteries = false;
            task.Settings.StopIfGoingOnBatteries = false;
            task.Settings.ExecutionTimeLimit = "PT0S";
            task.Settings.MultipleInstances = 2;
            dynamic trigger = task.Triggers.Create(9); // TASK_TRIGGER_LOGON
            trigger.UserId = sid;
            trigger.Delay = "PT10S";
            dynamic action = task.Actions.Create(0);
            action.Path = exe;
            action.WorkingDirectory = Path.GetDirectoryName(exe);
            action.Arguments = minimized ? "/minimized" : "";
            folder.RegisterTaskDefinition(name, task, old == null ? 2 : 4, sid, null, 3);
        }
        finally { Marshal.ReleaseComObject(scheduler); }
    }
}
