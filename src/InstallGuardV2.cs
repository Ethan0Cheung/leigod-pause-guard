using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using LeigodShutdownGuard;

public static class RepairInstall {
    [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h,uint m,IntPtr w,IntPtr l,uint flags,uint timeout,out IntPtr result);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern bool ShutdownBlockReasonQuery(IntPtr h,System.Text.StringBuilder text,ref uint size);
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    static void Save(Dictionary<string,object> d){try{Directory.CreateDirectory(GuardForm.Root);File.WriteAllText(Path.Combine(GuardForm.Root,"repair-v2-test.json"),Json.Serialize(d),System.Text.Encoding.UTF8);}catch(Exception ex){GuardForm.Log("installer result write failed: "+ex.GetType().Name);}}
    static string InstalledExe {get{return Path.Combine(GuardForm.Root,"LeigodShutdownGuard.exe");}}
    static bool IsInstalledProcess(Process p){try{return String.Equals(p.MainModule.FileName,InstalledExe,StringComparison.OrdinalIgnoreCase);}catch{return false;}}
    static bool HasRunningInstall(){foreach(var p in Process.GetProcessesByName("LeigodShutdownGuard")){using(p){if(IsInstalledProcess(p))return true;}}return false;}
    [STAThread] public static void Main(){Run(AppDomain.CurrentDomain.BaseDirectory,null);}
    public static void Run(string payloadDirectory,Action afterSuccess){
        Environment.ExitCode=1;
        NativeClient.SetProcessDPIAware();Application.EnableVisualStyles();
        var form=new Form{Text="雷神自动暂停 · V2.4.1 安装验证",Width=760,Height=290,StartPosition=FormStartPosition.CenterScreen};
        var label=new Label{Dock=DockStyle.Fill,Padding=new Padding(20),Text="正在验证客户端暂停状态和关机通知。安装过程不会开启时长，也不会关闭电脑。\r\n请保持雷神已登录、主窗口已展开。"};
        form.Controls.Add(label);
        form.Shown+=delegate{ThreadPool.QueueUserWorkItem(delegate{
            var d=new Dictionary<string,object>();bool installStarted=false,ok=false;int installedPid=0;string stage="initial",error="";
            try{
                Directory.CreateDirectory(GuardForm.Root);
                if(HasRunningInstall())throw new InvalidOperationException("已有保护程序正在运行。请先在盾牌托盘菜单中选择“停用并退出”，再重新安装。原有保护未改动。");
                string source=Path.Combine(payloadDirectory,"LeigodShutdownGuard.exe");
                if(!File.Exists(source))throw new InvalidOperationException("安装载荷缺失，请重新使用完整的 V2.4.1 安装程序。");
                stage="find-client-window";var payloadVersion=System.Reflection.AssemblyName.GetAssemblyName(source).Version;
                if(payloadVersion==null||payloadVersion.CompareTo(new Version(2,4,1,0))<0)throw new InvalidOperationException("安装载荷版本不正确，请重新使用完整的 V2.4.1 安装程序。");
                Thread.Sleep(500);IntPtr h=NativeClient.Find();
                if(h==IntPtr.Zero)throw new InvalidOperationException("未找到雷神主窗口。请先打开雷神、登录自己的账号并展开主窗口，再重试。");
                stage="observe-client";var before=NativeClient.Observe(h);
                d["serverBefore"]=new LeigodApi().Status(4000);d["realActiveStateObserved"]=before.Active;d["neverStartedTimer"]=true;Save(d);
                stage="native-pause";Outcome result=Check.Run(new NativeClientApi(),12000);d["nativePauseResult"]=result;Save(d);
                if(!result.Success)throw new InvalidOperationException(result.Detail);
                stage="paused-state-confirmation";
                int serverFirst=new LeigodApi().Status(4000);var first=NativeClient.Observe(h);
                Thread.Sleep(1300);var second=NativeClient.Observe(h);int serverSecond=new LeigodApi().Status(4000);
                d["counterPixelsStable"]=NativeClient.SameCounter(first,second); // diagnostic only
                d["clientPausedFirst"]=first.Paused&&!first.Active;d["clientPausedSecond"]=second.Paused&&!second.Active;
                d["serverFirst"]=serverFirst;d["serverSecond"]=serverSecond;
                Outcome verified=PauseVerification.Evaluate(serverFirst,serverSecond,first,second);d["pauseVerification"]=verified;Save(d);
                if(!verified.Success)throw new InvalidOperationException(verified.Detail);
                stage="install";DateTime began=DateTime.UtcNow;installStarted=true;
                var start=Process.Start(source);if(start!=null)start.Dispose();
                for(int i=0;i<60;i++){
                    Thread.Sleep(200);string meta=Path.Combine(GuardForm.Root,"installed.json");
                    if(!File.Exists(meta)||File.GetLastWriteTimeUtc(meta)<began)continue;
                    Dictionary<string,object> state;try{state=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(meta));}catch{continue;}
                    if(!state.ContainsKey("version")||Convert.ToInt32(state["version"])!=2||!state.ContainsKey("pid"))continue;
                    int candidate=Convert.ToInt32(state["pid"]);
                    try{using(var p=Process.GetProcessById(candidate)){if(p.HasExited||!IsInstalledProcess(p))continue;}}catch{continue;}
                    installedPid=candidate;d["installedState"]=state;break;
                }
                if(installedPid==0)throw new InvalidOperationException("保护程序未能成功启动，本次安装未完成。错误阶段：install。");
                if(!TaskStartup.IsRegistered())throw new InvalidOperationException("登录自启任务未成功登记，请使用自己的 Windows 管理员账号安装。");
                stage="startup-preflight";bool ready=false;
                for(int i=0;i<35;i++){
                    Thread.Sleep(200);string last=Path.Combine(GuardForm.Root,"last-check.json");
                    if(!File.Exists(last)||File.GetLastWriteTimeUtc(last)<began)continue;
                    Dictionary<string,object> state;try{state=Json.Deserialize<Dictionary<string,object>>(File.ReadAllText(last));}catch{continue;}
                    if(Convert.ToString(state["kind"])!="shutdown-preflight-test-no-power-action")continue;
                    if(!Convert.ToBoolean(state["success"]))throw new InvalidOperationException(Convert.ToString(state["detail"]));
                    ready=true;break;
                }
                if(!ready)throw new InvalidOperationException("启动后的暂停预检未在时限内完成，安装未通过。");
                stage="shutdown-handler";IntPtr gh;
                using(var p=Process.GetProcessById(installedPid)){p.Refresh();gh=p.MainWindowHandle;}
                if(gh==IntPtr.Zero)throw new InvalidOperationException("未找到关机保护窗口，安装未通过。");
                uint n=256;var reason=new System.Text.StringBuilder(256);
                bool registered=ShutdownBlockReasonQuery(gh,reason,ref n);d["proactiveShutdownReason"]=registered;
                IntPtr answer;bool sent=SendMessageTimeout(gh,0x0011,IntPtr.Zero,IntPtr.Zero,2,7000,out answer)!=IntPtr.Zero;
                d["shutdownReply"]=answer.ToInt64();d["noPowerAction"]=true;
                IntPtr ignored;SendMessageTimeout(gh,0x0016,IntPtr.Zero,IntPtr.Zero,2,1000,out ignored);
                n=256;reason=new System.Text.StringBuilder(256);
                bool rearmed=ShutdownBlockReasonQuery(gh,reason,ref n);d["reasonRearmedAfterCancelledTest"]=rearmed;
                ok=registered&&sent&&answer.ToInt64()==1&&rearmed;
                if(!ok)throw new InvalidOperationException("关机通知验证未通过，保护未启用。");
                if(afterSuccess!=null)afterSuccess();
                SendMessageTimeout(gh,0x0010,IntPtr.Zero,IntPtr.Zero,2,1000,out ignored);
            }catch(Exception ex){
                ok=false;
                if(ex is MissingMethodException||ex is TypeLoadException)error="程序兼容性检查失败（"+ex.GetType().Name+"）。请重新运行完整的 V2.4.1 安装程序。";
                else if(ex is InvalidOperationException)error=ex.Message;
                else if(ex is System.Net.WebException)error="连接雷神官方接口失败。请检查网络及雷神登录状态后重试。";
                else error="安装未通过（"+ex.GetType().Name+"）。阶段："+stage+"。错误已显示在本窗口。";
                d["errorType"]=ex.GetType().Name;d["failedStage"]=stage;d["detail"]=error;d["hresult"]=ex.HResult;
                // Network exception messages can contain a URL with a token. Log
                // method names only; a MissingMethodException carries a signature.
                if(ex is MissingMethodException)d["missingMethod"]=ex.Message;
                var frames=new System.Diagnostics.StackTrace(ex,false).GetFrames();var methods=new List<string>();
                if(frames!=null)foreach(var frame in frames){var method=frame.GetMethod();if(method!=null)methods.Add((method.DeclaringType==null?"":method.DeclaringType.FullName+".")+method.Name);}
                d["exceptionMethods"]=methods;
            }
            finally{
                if(!ok&&installStarted){
                    TaskStartup.Remove();
                    foreach(var p in Process.GetProcessesByName("LeigodShutdownGuard")){using(p){try{if(IsInstalledProcess(p)){p.Kill();p.WaitForExit(1500);}}catch{}}}
                    GuardForm.Write("installed.json",new{version=2,installed=false,running=false,startupRegistered=false,pendingRetry=true,time=DateTime.Now.ToString("s")});
                }
                d["success"]=ok;d["time"]=DateTime.Now.ToString("s");Save(d);Environment.ExitCode=ok?0:1;
            }
            form.BeginInvoke((MethodInvoker)delegate{
                label.Text=ok?"安装验证通过，保护已在后台运行，登录自启已登记。\r\n\r\n客户端暂停按钮、服务器暂停状态及模拟关机通知检查通过。没有实际关机，也没有开启计时。\r\n已添加桌面快捷方式，关闭此窗口后将打开控制面板。":"安装未通过：\r\n"+error+"\r\n\r\n请关闭此窗口，按提示处理后再安装。";
                if(ok){var timer=new System.Windows.Forms.Timer{Interval=6000};timer.Tick+=delegate{timer.Stop();form.Close();};timer.Start();}
            });
        });};Application.Run(form);
    }
}
