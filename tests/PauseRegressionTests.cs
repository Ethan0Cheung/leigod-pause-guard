using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using LeigodShutdownGuard;
public static class PauseRegressionTests {
    static readonly List<string> passed=new List<string>();
    static void Assert(bool result,string name){if(!result)throw new Exception(name);passed.Add(name);Console.WriteLine("PASS: "+name);}
    static NativeClient.Visual Paused(byte value){var b=new byte[80];for(int i=0;i<b.Length;i++)b[i]=value;return new NativeClient.Visual{Paused=true,Active=false,Counter=b};}
    public static int Main(string[] args){try{
        var first=Paused(0);var animated=Paused(220);
        Assert(!NativeClient.SameCounter(first,animated),"2.3 pixel-stability rejection reproduced with paused controls");
        Assert(PauseVerification.Evaluate(1,1,first,animated).Success,"2.4 accepts two server confirmations and paused controls despite animation");
        Assert(PauseVerification.ClientControlRemainsPaused(first,animated),"native pause verification is independent of animated counter pixels");
        Assert(!PauseVerification.Evaluate(1,0,first,animated).Success,"server resumes: block");
        Assert(!PauseVerification.Evaluate(0,1,first,animated).Success,"server not consistently paused: block");
        Assert(!PauseVerification.Evaluate(1,2,first,animated).Success,"unknown server status: block");
        var active=new NativeClient.Visual{Active=true,Paused=false,Counter=new byte[80]};
        Assert(!PauseVerification.Evaluate(1,1,first,active).Success,"client still active: block even if server says paused");
        Assert(!PauseVerification.ClientControlRemainsPaused(first,active),"native pause cannot pass while client control is active");
        var unknown=new NativeClient.Visual{Active=false,Paused=false,Counter=new byte[80]};
        Assert(!PauseVerification.Evaluate(1,1,first,unknown).Success,"unreadable client control: block");
        Assert(!PauseVerification.Evaluate(1,1,null,first).Success,"missing observation: block");
        Assert(PauseVerification.Evaluate(1,1,first,Paused(0)).Success,"ordinary stable paused state passes");
        File.WriteAllText(args[0],new JavaScriptSerializer().Serialize(new{passed=true,tests=passed,nativeWindowsRuntime=true,realClientOrPowerActions=false}));return 0;
    }catch(Exception e){Console.Error.WriteLine("FAIL: "+e.GetType().Name+": "+e.Message);return 1;}}
}
public static class PublicReleaseSecurityTests {
    public static void Run(string repo,string guard){
        string binary=System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(guard));
        if(!binary.Contains("level=\"asInvoker\"")||binary.Contains("level=\"requireAdministrator\""))throw new Exception("Packaged guard must not require elevation");
        string task=File.ReadAllText(Path.Combine(repo,"src","TaskStartup.cs"));
        if(!task.Contains("definition.Principal.RunLevel=0")||task.Contains("definition.Principal.RunLevel=1"))throw new Exception("Startup must run with limited privileges");
        string api=File.ReadAllText(Path.Combine(repo,"src","LeigodShutdownGuard.cs"));
        if(!api.Contains("request.AllowAutoRedirect=false"))throw new Exception("Requests must not follow redirects");
        Console.WriteLine("PASS: packaged guard manifest requests ordinary user privileges");
        Console.WriteLine("PASS: startup uses limited privileges");
        Console.WriteLine("PASS: automatic API redirects are disabled");
    }
}
