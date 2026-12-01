using System;
using System.Diagnostics;
using System.IO;
using System.Windows.Forms;
using Microsoft.Win32;
namespace LeigodShutdownGuard {
public static class UninstallEntry {
    [STAThread] public static void Main(){
        Application.EnableVisualStyles();
        if(MessageBox.Show("将移除当前 Windows 用户的关机保护和登录自启。\r\n请先自行确认雷神时长已暂停。\r\n本地检查日志会保留。是否继续？","卸载雷神关机保护",MessageBoxButtons.YesNo,MessageBoxIcon.Question)!=DialogResult.Yes)return;
        try{
            TaskStartup.Remove();
            if(TaskStartup.IsRegistered())throw new InvalidOperationException("无法移除登录自启任务。");
            using(var key=Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run",true))if(key!=null)key.DeleteValue("LeigodShutdownGuard",false);
            string path=Path.Combine(GuardForm.Root,"LeigodShutdownGuard.exe");
            foreach(var p in Process.GetProcessesByName("LeigodShutdownGuard")){
                using(p){try{if(String.Equals(p.MainModule.FileName,path,StringComparison.OrdinalIgnoreCase)){p.Kill();p.WaitForExit(3000);}}catch{}}
            }
            if(File.Exists(path))File.Delete(path);
            if(File.Exists(path+".config"))File.Delete(path+".config");
            GuardForm.Write("installed.json",new{installed=false,running=false,startupRegistered=false,time=DateTime.Now.ToString("s")});
            MessageBox.Show("保护程序和登录自启已移除。本地检查日志已保留。","卸载完成",MessageBoxButtons.OK,MessageBoxIcon.Information);
        }catch(Exception ex){MessageBox.Show("卸载未完成（"+ex.GetType().Name+"），请检查托盘和任务计划程序。","卸载未完成",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
}
}
