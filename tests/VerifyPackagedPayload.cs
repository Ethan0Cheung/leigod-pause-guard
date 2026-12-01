using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;
public static class VerifyPackagedPayload {
    public static int Main(string[] args){try{
        string setup=Path.GetFullPath(args[0]),dest=Path.GetFullPath(args[1]);
        var assembly=Assembly.LoadFile(setup);
        var method=assembly.GetType("SetupPayload",true).GetMethod("VerifyAndExtract");
        method.Invoke(null,new object[]{dest});
        string core=Path.Combine(dest,"LeigodShutdownGuard.exe");
        var version=AssemblyName.GetAssemblyName(core).Version;
        if(version!=new Version(2,4,1,0))throw new InvalidDataException("Wrong payload version");
        string hash;using(var sha=SHA256.Create())hash=BitConverter.ToString(sha.ComputeHash(File.ReadAllBytes(core))).Replace("-","").ToLowerInvariant();
        File.WriteAllText(args[2],new JavaScriptSerializer().Serialize(new{passed=true,version=version.ToString(),guardSha256=hash,nativeWindowsRuntime=Environment.OSVersion.Platform==PlatformID.Win32NT,clrVersion=Environment.Version.ToString(),installerMainExecuted=false,powerAction=false}));
        Console.WriteLine("PASS: actual single-file setup payload extracted and verified; Windows CLR "+Environment.Version);return 0;
    }catch(Exception ex){while(ex is TargetInvocationException&&ex.InnerException!=null)ex=ex.InnerException;Console.Error.WriteLine("FAIL: "+ex.GetType().Name+": "+ex.Message);return 1;}}
}
