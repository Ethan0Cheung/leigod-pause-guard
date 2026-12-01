using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using LeigodShutdownGuard;

public static class SetupPayload {
    public static readonly string[] Files=new string[]{"LeigodShutdownGuard.exe","LeigodShutdownGuard.exe.config","StartHere.exe","StartHere.exe.config","UninstallGuard.exe","UninstallGuard.exe.config","安装使用教程.html"};
    static readonly string[] Hashes=new string[]{"ec7f70fc431adcf90b0edab6231c18f8c0d1d70ba955523b35df415a5b9f4670","b6ff826d857bb05bbba0ed874a733429c0f78f41ac696cfed128fcbd33c5cd7b","30734b47f670d8cfbbbbb67f61b06838bd40449fa01762ca9a7c1bcc46b4092f","b6ff826d857bb05bbba0ed874a733429c0f78f41ac696cfed128fcbd33c5cd7b","4f02394b6542ae7a0fe64955966b02f8485893ff4f3858160ee4b011e1fdc52d","b6ff826d857bb05bbba0ed874a733429c0f78f41ac696cfed128fcbd33c5cd7b","d41445d4b7d236785fe790763ab2f2ea26ee4eb97b8936e4c1fb935a6817f63f"};
    public static string VerifyAndExtract(string directory){
        Directory.CreateDirectory(directory);
        string root=Path.GetFullPath(directory)+Path.DirectorySeparatorChar;
        var assembly=Assembly.GetExecutingAssembly();
        for(int i=0;i<Files.Length;i++){
            string path=Path.GetFullPath(Path.Combine(directory,Files[i]));
            if(!path.StartsWith(root,StringComparison.OrdinalIgnoreCase)||Path.GetFileName(Files[i])!=Files[i])throw new InvalidDataException("Invalid payload name");
            byte[] bytes;
            using(var input=assembly.GetManifestResourceStream("payload."+Files[i])){
                if(input==null)throw new InvalidDataException("Payload missing");
                using(var memory=new MemoryStream()){input.CopyTo(memory);bytes=memory.ToArray();}
            }
            using(var sha=SHA256.Create())if(BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()!=Hashes[i])throw new InvalidDataException("Payload checksum failed");
            File.WriteAllBytes(path,bytes);
        }
        var version=AssemblyName.GetAssemblyName(Path.Combine(directory,"LeigodShutdownGuard.exe")).Version;
        if(version==null||version.CompareTo(new Version(2,4,1,0))!=0)throw new InvalidDataException("Payload version failed");
        return directory;
    }
}
public static class SingleFileSetup {
    static void FinishInstall(string stage){
        string root=GuardForm.Root;Directory.CreateDirectory(root);
        string panel=Path.Combine(root,"StartHere.exe");
        foreach(var p in Process.GetProcessesByName("StartHere"))using(p){try{if(String.Equals(p.MainModule.FileName,panel,StringComparison.OrdinalIgnoreCase)){p.Kill();p.WaitForExit(2000);}}catch{}}
        foreach(var name in new string[]{"StartHere.exe","StartHere.exe.config","UninstallGuard.exe","UninstallGuard.exe.config","安装使用教程.html"})File.Copy(Path.Combine(stage,name),Path.Combine(root,name),true);
        string self=Assembly.GetExecutingAssembly().Location,installed=Path.Combine(root,"Setup.exe");
        if(!String.Equals(self,installed,StringComparison.OrdinalIgnoreCase))File.Copy(self,installed,true);
        string desktop=Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        dynamic shell=Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));
        string shortcut=Path.Combine(desktop,"雷神关机暂停保护.lnk");int suffix=1;
        while(File.Exists(shortcut)){
            dynamic previous=shell.CreateShortcut(shortcut);
            if(String.Equals((string)previous.TargetPath,panel,StringComparison.OrdinalIgnoreCase))break;
            shortcut=Path.Combine(desktop,"雷神关机暂停保护_"+suffix+".lnk");suffix++;
        }
        dynamic link=shell.CreateShortcut(shortcut);link.TargetPath=panel;link.WorkingDirectory=root;link.Description="启动、查看状态或卸载雷神关机暂停保护";link.Save();
        GuardForm.Write("desktop-shortcut.json",new{path=shortcut,time=DateTime.Now.ToString("s")});
    }
    [STAThread]public static void Main(string[] args){
        // This development-only entry point validates this exact deliverable's
        // embedded resources, without Windows UI, credentials, tasks or power actions.
        if(args.Length==2&&args[0]=="--verify-payload"){
            try{SetupPayload.VerifyAndExtract(args[1]);Console.WriteLine("PAYLOAD VERIFIED: "+SetupPayload.Files.Length+" files; version 2.4.1.0");Environment.ExitCode=0;}catch(Exception ex){Console.Error.WriteLine("PAYLOAD FAILED: "+ex.GetType().Name);Environment.ExitCode=1;}return;
        }
        bool created;
        using(var mutex=new System.Threading.Mutex(true,"Local\\LeigodPauseGuardSetup-"+WindowsIdentity.GetCurrent().User.Value,out created)){
            if(!created){MessageBox.Show("安装程序已经在运行，请完成当前窗口中的操作。","雷神关机暂停保护");return;}
            try{
                string stage=Path.Combine(GuardForm.Root,"setup","2.4.1.0-"+Guid.NewGuid().ToString("N"));
                SetupPayload.VerifyAndExtract(stage);
                RepairInstall.Run(stage,delegate{FinishInstall(stage);});
                if(Environment.ExitCode==0)Process.Start(new ProcessStartInfo{FileName=Path.Combine(GuardForm.Root,"StartHere.exe"),UseShellExecute=true});
            }catch(Exception ex){Environment.ExitCode=1;MessageBox.Show("安装未完成（"+ex.GetType().Name+"）。请重新使用完整的 V2.4.1 安装程序。","雷神关机暂停保护");}
        }
    }
}
