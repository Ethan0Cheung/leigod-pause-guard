using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace LeigodShutdownGuard {
public interface IPauseApi { int Status(int timeoutMs); void Pause(int timeoutMs); }
public sealed class Outcome { public bool Success; public string State; public string Detail; public long ElapsedMs; }
public static class Check {
    // Unknown/error responses never count as paused. No resume/start endpoint exists in this program.
    public static Outcome Run(IPauseApi api, int budgetMs) {
        var clock=Stopwatch.StartNew(); bool sent=false;
        try {
            int status=api.Status(Remaining(clock,budgetMs));
            if(status==1) return Result(true,"already-paused","已确认时长处于暂停状态。",clock);
            if(status!=0) throw new InvalidOperationException("未知时长状态，未放行关机。");
            api.Pause(Remaining(clock,budgetMs)); sent=true;
            if(api.Status(Remaining(clock,budgetMs))!=1) throw new InvalidOperationException("暂停后复核未通过，未放行关机。");
            return Result(true,"paused-and-verified","已暂停时长，并重新向雷神确认成功。",clock);
        } catch(Exception ex) { return Result(false,sent?"verification-failed":"check-failed",SafeError(ex),clock); }
    }
    static int Remaining(Stopwatch clock,int budget) { int left=budget-(int)clock.ElapsedMilliseconds; if(left<150) throw new TimeoutException(); return left; }
    static Outcome Result(bool ok,string state,string detail,Stopwatch c) { return new Outcome {Success=ok,State=state,Detail=detail,ElapsedMs=c.ElapsedMilliseconds}; }
    static string SafeError(Exception ex) {
        // Raw network exception text may contain a URL with a token; never log it.
        var web=ex as WebException;
        if(web!=null){var http=web.Response as HttpWebResponse;return "无法连接雷神确认暂停（"+web.Status+(http==null?"":" / HTTP "+(int)http.StatusCode)+"），请检查网络并手动暂停。";}
        if(ex is IOException) return "无法连接雷神确认暂停，请检查网络，并在雷神中手动暂停。";
        if(ex is TimeoutException) return "关机前检查超时，请稍后重新关机。";
        if(ex is InvalidOperationException) return ex.Message;
        return "检查失败（"+ex.GetType().Name+"），请在雷神中手动确认暂停。";
    }
}
public sealed class LeigodApi : IPauseApi {
    static readonly JavaScriptSerializer Json=new JavaScriptSerializer();
    readonly string cacheRoot;
    readonly Func<string,string,byte[],int,string> offlineTransport;
    public LeigodApi() : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),"leigod","lcache"),null) { }
    // Internal transport injection is used only by development tests with an
    // encrypted synthetic cache; normal construction always uses the official host.
    internal LeigodApi(string localCache,Func<string,string,byte[],int,string> transport) {
        cacheRoot=localCache;offlineTransport=transport;ServicePointManager.SecurityProtocol=SecurityProtocolType.Tls12;
    }
    public int Status(int timeoutMs) {
        var response=Call("/client/pause/status",timeoutMs); object data,status;
        var value=response.TryGetValue("data",out data)?data as Dictionary<string,object>:null;
        if(value==null || !value.TryGetValue("pause_status",out status)) throw new InvalidOperationException("雷神返回的状态格式已变化，请更新检查程序。");
        return Convert.ToInt32(status);
    }
    public void Pause(int timeoutMs) { Call("/client/pause",timeoutMs); }
    Dictionary<string,object> LoadAccount() {
        if(!Directory.Exists(cacheRoot)) throw new InvalidOperationException("未找到雷神登录状态，请先打开雷神并登录。");
        var files=new List<FileInfo>(new DirectoryInfo(cacheRoot).GetFiles());
        files.Sort(delegate(FileInfo a,FileInfo b){return b.LastWriteTimeUtc.CompareTo(a.LastWriteTimeUtc);});
        foreach(var file in files) {
            if(file.Length>262144 || file.Length<30) continue;
            try {
                string[] parts=File.ReadAllText(file.FullName,Encoding.UTF8).Split(new char[]{':'});
                if(parts.Length!=2 || parts[0].Length!=32) continue;
                using(var aes=Aes.Create()) using(var sha=SHA256.Create()) {
                    // This fixed application cache key matches the locally installed official client.
                    string hash=Hex(sha.ComputeHash(Encoding.UTF8.GetBytes("lllleigod")));
                    aes.Key=Encoding.UTF8.GetBytes(hash.Substring(0,32)); aes.IV=Unhex(parts[0]);
                    byte[] encrypted=Unhex(parts[1]);
                    byte[] clear=aes.CreateDecryptor().TransformFinalBlock(encrypted,0,encrypted.Length);
                    var account=Json.DeserializeObject(Encoding.UTF8.GetString(clear)) as Dictionary<string,object>;
                    if(account!=null && account.ContainsKey("account_token") && account.ContainsKey("pause_status") && !String.IsNullOrWhiteSpace(Convert.ToString(account["account_token"]))) return account;
                }
            } catch { /* unrelated cache entries are ignored; no decrypted data is logged */ }
        }
        throw new InvalidOperationException("未能读取雷神的有效登录状态，请打开雷神重新登录。");
    }
    Dictionary<string,object> Call(string path,int timeoutMs) {
        var clock=Stopwatch.StartNew(); var account=LoadAccount(); string version="11.3.3.2";
        string versionFile=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),"LeiGod_Acc","version_f.txt");
        if(File.Exists(versionFile)) version=File.ReadAllText(versionFile).Trim();
        string query="region_code=1&os_type=0&product_type=0&src_channel=guanwang_nn&locale=zh_CN"
            +"&client_version="+Uri.EscapeDataString(version)
            +"&hardware_id="+Uri.EscapeDataString(account.ContainsKey("hardware_id")?Convert.ToString(account["hardware_id"]):"")
            +"&account_token="+Uri.EscapeDataString(Convert.ToString(account["account_token"]));
        int left=timeoutMs-(int)clock.ElapsedMilliseconds; if(left<150) throw new TimeoutException();
        // Only the official HTTPS host is contacted; no credentials are copied into config or logs.
        var request=(HttpWebRequest)WebRequest.Create("https://api1.leigod.com"+path+"?"+query);
        request.AllowAutoRedirect=false; // Never forward login material to a redirected host.
        request.Method="POST"; request.ContentType="application/x-www-form-urlencoded"; request.Accept="*/*";
        request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
        request.UserAgent="LeigodShutdownGuard/1.0"; request.Timeout=left; request.ReadWriteTimeout=left;
        request.AutomaticDecompression=DecompressionMethods.GZip|DecompressionMethods.Deflate;
        byte[] body=Encoding.UTF8.GetBytes(Convert.ToBase64String(Rc4(Compress(Encoding.UTF8.GetBytes("{}")))));
        request.ContentLength=body.Length;
        string raw;
        if(offlineTransport!=null)raw=offlineTransport(path,query,body,left);
        else using(var watchdog=new System.Threading.Timer(delegate {try{request.Abort();}catch{}},null,left,Timeout.Infinite)) {
            using(var stream=request.GetRequestStream()) stream.Write(body,0,body.Length);
            using(var response=request.GetResponse()) using(var reader=new StreamReader(response.GetResponseStream(),Encoding.UTF8)) raw=reader.ReadToEnd();
        }
        {
            string text=raw.TrimStart(new char[0]).StartsWith("{")?raw:Encoding.UTF8.GetString(Decompress(Rc4(Convert.FromBase64String(raw.Trim().Trim(new char[]{'"'})))));
            var result=Json.DeserializeObject(text) as Dictionary<string,object>; object code;
            if(result==null || !result.TryGetValue("code",out code)) throw new InvalidOperationException("雷神返回了无法识别的结果，未放行关机。");
            int number=Convert.ToInt32(code);
            if(number!=0) throw new InvalidOperationException("雷神接口返回错误码 "+number+"，未放行关机，请在客户端检查登录及暂停状态。");
            return result;
        }
    }
    public static byte[] Rc4(byte[] bytes) {
        byte[] key=Encoding.UTF8.GetBytes("abc"); int[] s=new int[256]; for(int k=0;k<256;k++)s[k]=k;
        int j=0; for(int k=0;k<256;k++){j=(j+s[k]+key[k%key.Length])&255;int t=s[k];s[k]=s[j];s[j]=t;}
        byte[] output=new byte[bytes.Length]; int i=0;j=0;
        for(int k=0;k<bytes.Length;k++){i=(i+1)&255;j=(j+s[i])&255;int t=s[i];s[i]=s[j];s[j]=t;output[k]=(byte)(bytes[k]^s[(s[i]+s[j])&255]);}
        return output;
    }
    public static byte[] Compress(byte[] data) {
        using(var ms=new MemoryStream()) {
            ms.WriteByte(0x78);ms.WriteByte(0x9c);
            using(var zip=new DeflateStream(ms,CompressionMode.Compress,true))zip.Write(data,0,data.Length);
            uint a=1,b=0;foreach(byte value in data){a=(a+value)%65521;b=(b+a)%65521;}uint adler=(b<<16)|a;
            for(int k=24;k>=0;k-=8)ms.WriteByte((byte)(adler>>k));return ms.ToArray();
        }
    }
    public static byte[] Decompress(byte[] data) {
        if(data.Length<6)throw new InvalidDataException();
        using(var source=new MemoryStream(data,2,data.Length-6))using(var zip=new DeflateStream(source,CompressionMode.Decompress))using(var output=new MemoryStream()){zip.CopyTo(output);return output.ToArray();}
    }
    static string Hex(byte[] v){return BitConverter.ToString(v).Replace("-","").ToLowerInvariant();}
    static byte[] Unhex(string v){byte[] b=new byte[v.Length/2];for(int k=0;k<b.Length;k++)b[k]=Convert.ToByte(v.Substring(k*2,2),16);return b;}
}
public sealed class GuardForm : Form {
    const string RunName="LeigodShutdownGuard";
    public static readonly string Root=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),RunName);
    readonly NotifyIcon tray=new NotifyIcon(); readonly System.Windows.Forms.Timer inbox=new System.Windows.Forms.Timer();
    bool busy,alerted,ending,showSetup;
    Label setupLabel;
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern bool ShutdownBlockReasonCreate(IntPtr hwnd,string reason);
    [DllImport("user32.dll")]static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);
    [DllImport("kernel32.dll")]static extern bool SetProcessShutdownParameters(uint level,uint flags);
    public GuardForm(bool show) {
        showSetup=show;Text="雷神关机暂停保护";ShowInTaskbar=show;Size=new Size(600,240);StartPosition=FormStartPosition.CenterScreen;
        setupLabel=new Label{Dock=DockStyle.Fill,Padding=new Padding(24),Text="关机保护已启用，正在验证暂停状态……"};Controls.Add(setupLabel);
        var hide=new Button{Dock=DockStyle.Bottom,Height=45,Text="隐藏到托盘，继续后台保护"};hide.Click+=delegate{showSetup=false;ShowInTaskbar=false;Hide();};Controls.Add(hide);
        var handle=Handle;
        bool priority=SetProcessShutdownParameters(0x3ff,0);
        // Register before shutdown starts: a hidden window otherwise cannot reliably veto shutdown.
        bool reason=ShutdownBlockReasonCreate(handle,"关机前需要确认雷神时长已经暂停");
        tray.Icon=SystemIcons.Shield;tray.Text="雷神关机保护：关机前检查并暂停时长";
        var menu=new ContextMenuStrip();
        menu.Items.Add("立即检查并暂停（不关机）",null,delegate{RunManual();});
        menu.Items.Add("查看最近检查记录",null,delegate{Process.Start("notepad.exe","\""+Path.Combine(Root,"guard.log")+"\"");});
        menu.Items.Add("停用并退出",null,delegate{Disable(false);});
        menu.Items.Add("卸载关机保护",null,delegate{Disable(true);});
        tray.ContextMenuStrip=menu;tray.Visible=true;tray.DoubleClick+=delegate{RunManual();};
        inbox.Interval=750;inbox.Tick+=delegate{ProcessInbox();};inbox.Start();
        Log("v2 started; shutdown-priority="+priority+"; proactive-reason="+reason);
        Write("installed.json",new{version=2,installed=true,running=true,pid=Process.GetCurrentProcess().Id,shutdownPriority=priority,proactiveReason=reason,startupRegistered=TaskStartup.IsRegistered(),startupMechanism="current-user-logon-task-limited-privileges",installedPath=Application.ExecutablePath,time=DateTime.Now.ToString("s")});
        // Explicit installation tests may pause; a normal login never pauses a running timer.
        if(show)BeginInvoke((MethodInvoker)delegate{RunManual(false);});
    }
    protected override void SetVisibleCore(bool value){base.SetVisibleCore(showSetup&&value);}
    protected override void OnFormClosing(FormClosingEventArgs e){if(!ending&&e.CloseReason==CloseReason.UserClosing){e.Cancel=true;showSetup=false;ShowInTaskbar=false;Hide();}base.OnFormClosing(e);}
    protected override void WndProc(ref Message m){
        if(m.Msg==0x0011){ // WM_QUERYENDSESSION: preserves the original shutdown, restart or logoff action.
            if((m.LParam.ToInt64()&1)!=0){m.Result=new IntPtr(1);return;} // Restart Manager is not user shutdown.
            if(busy){ShutdownBlockReasonCreate(Handle,"正在确认雷神暂停状态，请稍后重试关机");Log("shutdown blocked: another check running");m.Result=IntPtr.Zero;return;}
            busy=true;ShutdownBlockReasonCreate(Handle,"正在确认雷神时长已暂停，防止关机后继续扣时");
            Outcome result;try{result=Check.Run(new LeigodApi(),4400);}finally{busy=false;}
            Record("shutdown",result);if(result.Success)ShutdownBlockReasonDestroy(Handle);m.Result=result.Success?new IntPtr(1):IntPtr.Zero;
            if(!result.Success&&!alerted){alerted=true;BeginInvoke((MethodInvoker)delegate{
                MessageBox.Show("本次关机未获放行，因为还没有确认雷神时长已暂停。\r\n\r\n"+result.Detail+"\r\n\r\n请在雷神暂停成功后，再点一次关机。","雷神关机保护",MessageBoxButtons.OK,MessageBoxIcon.Warning);alerted=false;
            });}return;
        }
        if(m.Msg==0x0016){if(m.WParam!=IntPtr.Zero){ending=true;tray.Visible=false;inbox.Stop();Log("Windows confirmed end session");}else{ShutdownBlockReasonCreate(Handle,"关机前需要确认雷神时长已经暂停");Log("end session cancelled; proactive protection rearmed");}}
        base.WndProc(ref m);
    }
    void RunManual(bool notify=true){
        if(busy||ending)return;busy=true;
        ThreadPool.QueueUserWorkItem(delegate{
            Outcome result=Check.Run(notify?(IPauseApi)new NativeClientApi():new LeigodApi(),notify?12000:4400);Record(notify?"manual-native-client-and-server":"shutdown-preflight-test-no-power-action",result);
            try{BeginInvoke((MethodInvoker)delegate{busy=false;setupLabel.Text=(result.Success?"已启用开机自启，暂停检查通过。\r\n\r\n":"已启用，但暂停检查失败。\r\n\r\n")+result.Detail+"\r\n\r\n以后照常点 Windows 关机即可。";if(notify)tray.ShowBalloonTip(5000,"雷神关机保护",result.Success?"已核对雷神客户端按钮及服务器暂停状态。":result.Detail,result.Success?ToolTipIcon.Info:ToolTipIcon.Warning);});}catch{}
        });
    }
    void ProcessInbox(){
        if(busy||ending)return;string file=Path.Combine(Root,"check.request");if(!File.Exists(file))return;
        try{File.Delete(file);}catch{return;}busy=true;
        // Same production decision path and deadline, without issuing any Windows power action.
        Outcome result=Check.Run(new LeigodApi(),4400);Record("shutdown-preflight-test-no-power-action",result);busy=false;
    }
    void Disable(bool uninstall){
        TaskStartup.Remove();
        using(var key=Registry.CurrentUser.OpenSubKey("Software\\Microsoft\\Windows\\CurrentVersion\\Run",true))if(key!=null)key.DeleteValue(RunName,false);
        Log(uninstall?"uninstalled: startup removed; program files retained":"disabled: startup removed");
        Write("installed.json",new{installed=!uninstall,running=false,startup=false,time=DateTime.Now.ToString("s")});ending=true;tray.Visible=false;Application.Exit();
    }
    public static void Log(string message){try{Directory.CreateDirectory(Root);string path=Path.Combine(Root,"guard.log");lock(typeof(GuardForm)){if(File.Exists(path)&&new FileInfo(path).Length>1048576)File.WriteAllText(path,"");File.AppendAllText(path,DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")+" "+message+Environment.NewLine,Encoding.UTF8);}}catch{}}
    public static void Write(string file,object data){try{Directory.CreateDirectory(Root);File.WriteAllText(Path.Combine(Root,file),new JavaScriptSerializer().Serialize(data),Encoding.UTF8);}catch{}}
    static void Record(string kind,Outcome r){Write("last-check.json",new{kind=kind,success=r.Success,state=r.State,detail=r.Detail,elapsedMs=r.ElapsedMs,time=DateTime.Now.ToString("s")});Log(kind+": "+r.State+"; success="+r.Success+"; "+r.ElapsedMs+"ms; "+r.Detail);}
    protected override void Dispose(bool disposing){if(disposing){tray.Dispose();inbox.Dispose();}base.Dispose(disposing);}
}
public static class Program {
    [STAThread]public static void Main(string[] args){
        if(args.Length>0&&args[0]=="--self-test"){SelfTests.Run();return;}
        NativeClient.SetProcessDPIAware();
        Directory.CreateDirectory(GuardForm.Root);string installed=Path.Combine(GuardForm.Root,"LeigodShutdownGuard.exe"),self=Assembly.GetExecutingAssembly().Location;
        if(!String.Equals(self,installed,StringComparison.OrdinalIgnoreCase)){
            File.Copy(self,installed,true);
            if(File.Exists(self+".config"))File.Copy(self+".config",installed+".config",true);
            TaskStartup.Register(installed);
            Process.Start(installed,"--show");return;
        }
        bool created;using(var mutex=new Mutex(true,"Local\\LeigodShutdownGuard-"+System.Security.Principal.WindowsIdentity.GetCurrent().User.Value,out created)){
            if(!created)return;
            try{
                Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.Run(new GuardForm(args.Length==0||args[0]!="--background"));
            }catch(Exception ex){GuardForm.Log("startup failed: "+ex.GetType().Name);MessageBox.Show("关机保护未能启动（"+ex.GetType().Name+"）。请检查文件权限。","雷神关机保护",MessageBoxButtons.OK,MessageBoxIcon.Warning);}
        }
    }
}
public static class SelfTests {
    sealed class Fake:IPauseApi{
        public Queue<int> Values=new Queue<int>();public int PauseCalls;public bool FailPause,FailStatus;public int Delay;
        public int Status(int timeout){if(Delay>0)Thread.Sleep(Delay);if(FailStatus)throw new WebException();return Values.Dequeue();}
        public void Pause(int timeout){PauseCalls++;if(FailPause)throw new WebException();}
    }
    public static void Run(){
        var checks=new List<string>();Action<bool,string> assert=delegate(bool ok,string name){if(!ok)throw new Exception(name);checks.Add(name);};
        var p=new Fake();p.Values.Enqueue(1);assert(Check.Run(p,1000).Success&&p.PauseCalls==0,"already paused: allow; no pause/start call");
        var a=new Fake();a.Values.Enqueue(0);a.Values.Enqueue(1);assert(Check.Run(a,1000).Success&&a.PauseCalls==1,"active: pause once, verify, allow");
        var u=new Fake();u.Values.Enqueue(0);u.Values.Enqueue(0);assert(!Check.Run(u,1000).Success,"pause unconfirmed: block");
        var n=new Fake{FailStatus=true};assert(!Check.Run(n,1000).Success&&n.PauseCalls==0,"network failure: block");
        var f=new Fake{FailPause=true};f.Values.Enqueue(0);assert(!Check.Run(f,1000).Success,"pause API failure: block");
        var x=new Fake();x.Values.Enqueue(2);assert(!Check.Run(x,1000).Success&&x.PauseCalls==0,"unknown state: block");
        var s=new Fake{Delay=80};s.Values.Enqueue(0);assert(!Check.Run(s,200).Success&&s.PauseCalls==0,"deadline exhausted: block");
        byte[] raw=Encoding.UTF8.GetBytes("{\"code\":0,\"data\":{\"pause_status\":1}}");
        assert(Encoding.UTF8.GetString(raw)==Encoding.UTF8.GetString(LeigodApi.Decompress(LeigodApi.Rc4(LeigodApi.Rc4(LeigodApi.Compress(raw))))),"client wire format round trip");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location),"self-test-result.json"),new JavaScriptSerializer().Serialize(new{passed=true,tests=checks}),Encoding.UTF8);
    }
}
}
