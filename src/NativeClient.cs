using System;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace LeigodShutdownGuard {
// Manual actions use the real client's button. Never click a light/paused button.
public sealed class NativeClientApi : IPauseApi {
    readonly LeigodApi billing=new LeigodApi();
    public int Status(int timeoutMs) {
        int server=billing.Status(timeoutMs);
        if(server!=1)return server;
        IntPtr window=NativeClient.Find();
        if(window==IntPtr.Zero)return 1;
        var visual=NativeClient.Observe(window);
        if(visual.Active)return 0; // Server and client disagree: synchronize the native client.
        if(!visual.Paused)throw new InvalidOperationException("无法确认雷神按钮状态，请将雷神主窗口打开后再试。");
        return 1;
    }
    public void Pause(int timeoutMs) {
        IntPtr window=NativeClient.Find();
        if(window==IntPtr.Zero){billing.Pause(timeoutMs);return;}
        var before=NativeClient.Observe(window);
        if(before.Active)NativeClient.ClickPause(window,before);
        else if(!before.Paused)throw new InvalidOperationException("未找到明确的暂停按钮，已停止操作，避免误开启时长。");
        var watch=Stopwatch.StartNew();
        while(watch.ElapsedMilliseconds<Math.Min(timeoutMs,3500)) {
            Thread.Sleep(180);var after=NativeClient.Observe(window);
            if(after.Paused) {
                // Observe the paused control across a full second. Nearby gift/ad
                // animation changes timer-area pixels; Check.Run independently
                // rechecks the authoritative billing state after Pause returns.
                Thread.Sleep(1100);var stable=NativeClient.Observe(window);
                if(PauseVerification.ClientControlRemainsPaused(after,stable))return;
            }
        }
        throw new InvalidOperationException("雷神客户端尚未持续显示暂停状态，未确认暂停成功。");
    }
}
public static class NativeClient {
    [StructLayout(LayoutKind.Sequential)]public struct RECT {public int L,T,R,B;}
    [StructLayout(LayoutKind.Sequential)]struct POINT {public int X,Y;}
    public sealed class Visual {public bool Active,Paused;public RECT Bounds;public byte[] Counter;public double Red,Light;}
    delegate bool EnumProc(IntPtr h,IntPtr p);
    [DllImport("user32.dll")]static extern bool EnumWindows(EnumProc proc,IntPtr p);
    [DllImport("user32.dll")]static extern uint GetWindowThreadProcessId(IntPtr h,out uint pid);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetWindowText(IntPtr h,System.Text.StringBuilder s,int n);
    [DllImport("user32.dll")]static extern bool GetWindowRect(IntPtr h,out RECT r);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")]static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")]static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")]static extern bool ShowWindow(IntPtr h,int mode);
    [DllImport("user32.dll")]static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll",SetLastError=true)]static extern bool PrintWindow(IntPtr h,IntPtr dc,uint flags);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")]static extern bool SetCursorPos(int x,int y);
    [DllImport("user32.dll")]static extern void mouse_event(uint f,uint x,uint y,uint data,UIntPtr extra);
    [DllImport("user32.dll")]static extern bool EnumChildWindows(IntPtr h,EnumProc proc,IntPtr p);
    [DllImport("user32.dll",CharSet=CharSet.Unicode)]static extern int GetClassName(IntPtr h,System.Text.StringBuilder s,int size);
    [DllImport("user32.dll")]static extern bool ScreenToClient(IntPtr h,ref POINT p);
    [DllImport("user32.dll",SetLastError=true)]static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
    [DllImport("user32.dll")]public static extern bool SetProcessDPIAware();
    public static IntPtr Find() {
        var ids=new System.Collections.Generic.HashSet<int>();foreach(var p in Process.GetProcessesByName("leigod"))ids.Add(p.Id);
        IntPtr found=IntPtr.Zero;
        EnumWindows(delegate(IntPtr h,IntPtr p){uint id;GetWindowThreadProcessId(h,out id);if(!ids.Contains((int)id))return true;var title=new System.Text.StringBuilder(256);GetWindowText(h,title,256);if(title.ToString()=="雷神加速器"){found=h;return false;}return true;},IntPtr.Zero);return found;
    }
    public static Visual Observe(IntPtr window) {
        if(IsIconic(window)){ShowWindow(window,9);Thread.Sleep(150);}
        else if(!IsWindowVisible(window)){ShowWindow(window,4);Thread.Sleep(150);}
        RECT rect;if(!GetWindowRect(window,out rect))throw new InvalidOperationException("无法读取雷神窗口。");
        int w=rect.R-rect.L,h=rect.B-rect.T;
        if(w<900||h<550||w/(double)h<1.4||w/(double)h>1.8)throw new InvalidOperationException("雷神窗口尺寸不在已验证范围，请恢复主窗口后再试。");
        int red=0,light=0,total=0;
        byte[] counter;
        using(var bitmap=new Bitmap(w,h)) {
            // Capture the client itself so installer windows cannot cover its header.
            bool captured;using(var g=Graphics.FromImage(bitmap)){IntPtr dc=g.GetHdc();try{captured=PrintWindow(window,dc,2);}finally{g.ReleaseHdc(dc);}}
            if(!captured||!HasReadableHeader(bitmap)){
                SetForegroundWindow(window);Thread.Sleep(120);
                if(GetForegroundWindow()!=window)throw new InvalidOperationException("无法读取雷神窗口内容，请将雷神窗口展开后再试。");
                using(var g=Graphics.FromImage(bitmap))g.CopyFromScreen(rect.L,rect.T,0,0,bitmap.Size);
                if(!HasReadableHeader(bitmap))throw new InvalidOperationException("雷神窗口图像未能正确读取，未执行点击。");
            }
            for(int y=(int)(h*.014);y<(int)(h*.05);y++)for(int x=(int)(w*.779);x<(int)(w*.843);x++) {
                var c=bitmap.GetPixel(x,y);total++;
                if(c.R>150&&c.G<110&&c.B<120)red++;
                if(c.R>175&&c.G>175&&c.B>175)light++;
            }
            var bytes=new System.Collections.Generic.List<byte>();
            for(int y=(int)(h*.018);y<(int)(h*.044);y+=2)for(int x=(int)(w*.65);x<(int)(w*.769);x+=2){var c=bitmap.GetPixel(x,y);bytes.Add((byte)((c.R+c.G+c.B)/3));}
            counter=bytes.ToArray();
        }
        double rr=red/(double)total,ll=light/(double)total;
        return new Visual{Active=rr>.32&&ll<.45,Paused=rr<.03&&ll>.5,Red=rr,Light=ll,Bounds=rect,Counter=counter};
    }
    static bool HasReadableHeader(Bitmap b){
        var background=b.GetPixel((int)(b.Width*.58),(int)(b.Height*.032));
        if(background.R+background.G+background.B>240)return false;
        int readable=0,total=0;
        for(int y=(int)(b.Height*.014);y<(int)(b.Height*.05);y+=2)for(int x=(int)(b.Width*.779);x<(int)(b.Width*.843);x+=2){var c=b.GetPixel(x,y);total++;if((c.R>150&&c.G<110&&c.B<120)||(c.R>175&&c.G>175&&c.B>175))readable++;}
        return total>0&&readable/(double)total>.32;
    }
    public static void ClickPause(IntPtr window,Visual observed) {
        var fresh=Observe(window);
        if(!fresh.Active) {if(fresh.Paused)return;throw new InvalidOperationException("按钮状态变化，已取消点击。");}
        Click(window,fresh.Bounds);
    }
    // Only ClickPause may call this after observing an active red button.
    static void Click(IntPtr window,RECT rect) {
        POINT point=new POINT{X=rect.L+(int)((rect.R-rect.L)*.811),Y=rect.T+(int)((rect.B-rect.T)*.033)};
        IntPtr receiver=IntPtr.Zero;
        EnumChildWindows(window,delegate(IntPtr child,IntPtr p){var cls=new System.Text.StringBuilder(256);GetClassName(child,cls,256);if(cls.ToString()=="Chrome_RenderWidgetHostHWND"){RECT r;if(GetWindowRect(child,out r)&&point.X>=r.L&&point.X<r.R&&point.Y>=r.T&&point.Y<r.B){receiver=child;return false;}}return true;},IntPtr.Zero);
        if(receiver==IntPtr.Zero)throw new InvalidOperationException("未找到雷神的界面接收窗口，未执行点击。");
        ScreenToClient(receiver,ref point);IntPtr xy=new IntPtr((point.Y<<16)|(point.X&65535));
        if(!PostMessage(receiver,0x0200,IntPtr.Zero,xy)||!PostMessage(receiver,0x0201,new IntPtr(1),xy)||!PostMessage(receiver,0x0202,IntPtr.Zero,xy))
            throw new InvalidOperationException("Windows 拒绝向雷神发送操作，错误码 "+Marshal.GetLastWin32Error()+"。");
        Thread.Sleep(80);
    }
    public static bool SameCounter(Visual a,Visual b){if(a.Counter.Length!=b.Counter.Length)return false;int changed=0;for(int i=0;i<a.Counter.Length;i++)if(Math.Abs(a.Counter[i]-b.Counter[i])>20)changed++;return changed<4;}
}
}
