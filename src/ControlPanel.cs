using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
public static class ControlPanel {
    static Label status;
    static string Base {get{return AppDomain.CurrentDomain.BaseDirectory;}}
    static string Installed {get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"LeigodShutdownGuard","LeigodShutdownGuard.exe");}}
    static void RefreshStatus(){
        int count=0;string ids="";int session=Process.GetCurrentProcess().SessionId;
        foreach(var p in Process.GetProcessesByName("LeigodShutdownGuard")){using(p){try{if(p.SessionId==session){count++;ids+=(ids==""?"":", ")+p.Id;}}catch{}}}
        status.ForeColor=count>0?Color.DarkGreen:Color.DarkRed;
        status.Text=count>0?"当前登录会话查到保护进程，PID："+ids+"。\r\n请同时查看托盘盾牌和雷神暂停结果。":"当前登录会话未查到保护进程。\r\n请先安装，或点击“启动已安装的保护”。";
    }
    static void Launch(string path,string args){
        try{
            if(!File.Exists(path))throw new FileNotFoundException("未找到对应程序，请重新运行 V2.4.1 安装程序。");
            var p=Process.Start(new ProcessStartInfo{FileName=path,Arguments=args,UseShellExecute=true});if(p!=null)p.Dispose();
        }catch(System.ComponentModel.Win32Exception ex){MessageBox.Show(ex.NativeErrorCode==1223?"管理员授权已取消，未启动对应操作。":"Windows 未能启动该程序，错误码："+ex.NativeErrorCode,"启动结果");}
        catch(Exception ex){MessageBox.Show(ex is FileNotFoundException?ex.Message:"启动未完成（"+ex.GetType().Name+"）。","启动结果");}
    }
    [STAThread]public static void Main(){
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        var form=new Form{Text="雷神关机自动暂停 · Windows 修复版 V2.4.1",Width=720,Height=400,StartPosition=FormStartPosition.CenterScreen};
        var intro=new Label{Dock=DockStyle.Top,Height=86,Padding=new Padding(18),Text="首次使用：打开雷神 → 登录自己的账号 → 手动暂停时长 → 展开主窗口 → 点击安装。\r\n安装不会开启计时，也不会真正关机；管理员授权由你本人确认。"};
        status=new Label{Dock=DockStyle.Top,Height=90,Padding=new Padding(18)};
        var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(18),AutoScroll=true};
        Action<string,Action> add=delegate(string text,Action action){var b=new Button{Text=text,Width=210,Height=48,Margin=new Padding(4)};b.Click+=delegate{action();};buttons.Controls.Add(b);};
        add("首次安装 / 重新安装",delegate{Launch(Path.Combine(Base,"Setup.exe"),"");});
        add("启动已安装的保护",delegate{Launch(Installed,"--background");});
        add("刷新运行状态",delegate{RefreshStatus();});
        add("打开安装使用教程",delegate{Launch(Path.Combine(Base,"安装使用教程.html"),"");});
        add("卸载关机保护",delegate{Launch(Path.Combine(Base,"UninstallGuard.exe"),"");});
        form.Controls.Add(buttons);form.Controls.Add(status);form.Controls.Add(intro);
        var timer=new System.Windows.Forms.Timer{Interval=2000};timer.Tick+=delegate{RefreshStatus();};form.Shown+=delegate{RefreshStatus();timer.Start();};form.FormClosed+=delegate{timer.Dispose();};
        Application.Run(form);
    }
}
