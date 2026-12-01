using System;
using System.IO;
using System.Security.Principal;
using Microsoft.Win32;
namespace LeigodShutdownGuard {
public static class TaskStartup {
    const string Name="LeigodShutdownGuard";
    public static void Register(string executable) {
        if(!new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator))
            throw new InvalidOperationException("需要先由你确认 Windows 管理员授权。");
        dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));scheduler.Connect();
        dynamic definition=scheduler.NewTask(0);
        string user=WindowsIdentity.GetCurrent().Name;
        definition.RegistrationInfo.Description="当前用户登录后运行雷神关机保护；不保存账号密码。";
        definition.Principal.UserId=user;definition.Principal.LogonType=3;definition.Principal.RunLevel=0;
        definition.Settings.DisallowStartIfOnBatteries=false;definition.Settings.StopIfGoingOnBatteries=false;
        definition.Settings.ExecutionTimeLimit="PT0S";definition.Settings.MultipleInstances=2;definition.Settings.StartWhenAvailable=true;
        dynamic trigger=definition.Triggers.Create(9);trigger.UserId=user;trigger.Delay="PT8S";
        dynamic action=definition.Actions.Create(0);action.Path=executable;action.Arguments="--background";action.WorkingDirectory=Path.GetDirectoryName(executable);
        scheduler.GetFolder("\\").RegisterTaskDefinition(Name,definition,6,user,null,3,null);
        using(var key=Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run",true))if(key!=null)key.DeleteValue(Name,false);
    }
    public static bool IsRegistered(){try{dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));scheduler.Connect();dynamic task=scheduler.GetFolder("\\").GetTask(Name);return task.Enabled;}catch{return false;}}
    public static void Remove(){try{dynamic scheduler=Activator.CreateInstance(Type.GetTypeFromProgID("Schedule.Service"));scheduler.Connect();scheduler.GetFolder("\\").DeleteTask(Name,0);}catch{}}
}
}
