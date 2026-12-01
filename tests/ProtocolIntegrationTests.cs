using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

public static class ProtocolIntegrationTests {
    static Assembly guard;
    static string fixtures;
    static readonly List<string> passed=new List<string>();
    static void Assert(bool value,string name){if(!value)throw new Exception("Assertion failed: "+name);}
    static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
    static byte[] Rc4(byte[] bytes){
        byte[] key=Encoding.ASCII.GetBytes("abc");var state=new int[256];for(int n=0;n<256;n++)state[n]=n;
        int j=0;for(int n=0;n<256;n++){j=(j+state[n]+key[n%key.Length])%256;int t=state[n];state[n]=state[j];state[j]=t;}
        int i=0;j=0;byte[] result=new byte[bytes.Length];
        for(int n=0;n<bytes.Length;n++){i=(i+1)%256;j=(j+state[i])%256;int t=state[i];state[i]=state[j];state[j]=t;result[n]=(byte)(bytes[n]^state[(state[i]+state[j])%256]);}return result;
    }
    static string ValidCache(){
        string path=Path.Combine(fixtures,"cache-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(path);
        byte[] iv=new byte[16];for(int i=0;i<iv.Length;i++)iv[i]=(byte)i;
        byte[] clear=Encoding.UTF8.GetBytes("{\"account_token\":\"OFFLINE_TEST_TOKEN\",\"hardware_id\":\"OFFLINE DEVICE + /\",\"pause_status\":1}");
        using(var aes=Aes.Create())using(var sha=SHA256.Create()){
            aes.Key=Encoding.UTF8.GetBytes(Hex(sha.ComputeHash(Encoding.UTF8.GetBytes("lllleigod"))).Substring(0,32));aes.IV=iv;
            File.WriteAllText(Path.Combine(path,"valid.cache"),Hex(iv)+":"+Hex(aes.CreateEncryptor().TransformFinalBlock(clear,0,clear.Length)),Encoding.UTF8);
        }
        // Unrelated invalid entries must not prevent a valid login cache loading.
        File.WriteAllText(Path.Combine(path,"unrelated.cache"),new string('X',90));return path;
    }
    sealed class Server {
        public int State,StatusCalls,PauseCalls,Requests;
        public bool LeaveActive,NetworkFailure,Plain,InvalidData,ServerError;
        public string Respond(string path,string query,byte[] body,int timeout){
            Requests++;Assert(timeout>0,"positive request timeout");
            Assert(query.Contains("account_token=OFFLINE_TEST_TOKEN"),"synthetic token loaded from encrypted cache");
            Assert(query.Contains("hardware_id=OFFLINE%20DEVICE%20%2B%20%2F"),"query escaping");
            byte[] zlib=Rc4(Convert.FromBase64String(Encoding.UTF8.GetString(body)));
            Assert(zlib.Length>6&&zlib[0]==0x78,"client zlib wrapper");
            using(var input=new MemoryStream(zlib,2,zlib.Length-6))using(var zip=new DeflateStream(input,CompressionMode.Decompress))using(var output=new MemoryStream()){
                zip.CopyTo(output);Assert(Encoding.UTF8.GetString(output.ToArray())=="{}","client request protocol decoded independently");
            }
            if(path=="/client/pause/status"){
                StatusCalls++;
                if(NetworkFailure)throw new WebException("https://api1.leigod.com/?account_token=SECRET_TEST_VALUE",WebExceptionStatus.ConnectFailure);
                if(ServerError)return File.ReadAllText(Path.Combine(fixtures,"error.response"));
                if(InvalidData)return File.ReadAllText(Path.Combine(fixtures,"no-data.response"));
                if(Plain)return " \r\n"+"{\"code\":0,\"data\":{\"pause_status\":"+State+"}}";
                return " \r\n\""+File.ReadAllText(Path.Combine(fixtures,"status-"+State+".response"))+"\"\r\n ";
            }
            Assert(path=="/client/pause","no resume or unexpected route");PauseCalls++;
            if(!LeaveActive)State=1;
            return File.ReadAllText(Path.Combine(fixtures,"pause.response"));
        }
    }
    static object Api(string cache,Server server){
        var api=guard.GetType("LeigodShutdownGuard.LeigodApi",true);
        var ctor=api.GetConstructor(BindingFlags.Instance|BindingFlags.NonPublic,null,new Type[]{typeof(string),typeof(Func<string,string,byte[],int,string>)},null);
        Assert(ctor!=null,"actual production API transport seam");
        return ctor.Invoke(new object[]{cache,new Func<string,string,byte[],int,string>(server.Respond)});
    }
    static object Run(object api){return guard.GetType("LeigodShutdownGuard.Check",true).GetMethod("Run").Invoke(null,new object[]{api,5000});}
    static bool Success(object result){return (bool)result.GetType().GetField("Success").GetValue(result);}
    static string Detail(object result){return (string)result.GetType().GetField("Detail").GetValue(result);}
    static void Case(string name,Action test){test();passed.Add(name);Console.WriteLine("PASS: "+name);}
    public static int Main(string[] args){
        try{
            string core=Path.GetFullPath(args[0]);fixtures=Path.GetFullPath(args[1]);
            guard=Assembly.LoadFrom(core);Assert(guard.GetName().Version==new Version(2,4,1,0),"production payload version");
            Case("actual embedded guard: original eight state and encoding checks",delegate{guard.GetType("LeigodShutdownGuard.SelfTests",true).GetMethod("Run").Invoke(null,null);});
            Case("encrypted login cache -> encoded status -> pause -> encoded status recheck",delegate{
                var s=new Server{State=0};object r=Run(Api(ValidCache(),s));Assert(Success(r)&&s.PauseCalls==1&&s.StatusCalls==2&&s.State==1,"active pause and verify");
            });
            Case("already paused: real API path makes no pause request",delegate{
                var s=new Server{State=1};object r=Run(Api(ValidCache(),s));Assert(Success(r)&&s.PauseCalls==0&&s.StatusCalls==1,"already paused");
            });
            Case("whitespace-prefixed plain JSON status is accepted",delegate{
                var s=new Server{State=1,Plain=true};Assert(Success(Run(Api(ValidCache(),s)))&&s.PauseCalls==0,"plain JSON");
            });
            Case("pause response without confirmed state change blocks shutdown",delegate{
                var s=new Server{State=0,LeaveActive=true};Assert(!Success(Run(Api(ValidCache(),s)))&&s.PauseCalls==1&&s.StatusCalls==2,"unconfirmed pause");
            });
            Case("unknown status blocks without pause or resume",delegate{
                var s=new Server{State=2};Assert(!Success(Run(Api(ValidCache(),s)))&&s.PauseCalls==0,"unknown status");
            });
            Case("network failure blocks and never exposes the token in error detail",delegate{
                var s=new Server{State=0,NetworkFailure=true};object r=Run(Api(ValidCache(),s));Assert(!Success(r)&&s.PauseCalls==0&&!Detail(r).Contains("SECRET_TEST_VALUE")&&!Detail(r).Contains("account_token"),"safe network failure");
            });
            Case("nonzero encoded server error blocks",delegate{
                var s=new Server{State=0,ServerError=true};Assert(!Success(Run(Api(ValidCache(),s)))&&s.PauseCalls==0,"server error");
            });
            Case("missing pause_status in server payload blocks",delegate{
                var s=new Server{State=0,InvalidData=true};Assert(!Success(Run(Api(ValidCache(),s)))&&s.PauseCalls==0,"missing status");
            });
            Case("invalid cache is rejected before any request",delegate{
                string p=Path.Combine(fixtures,"invalid-"+Guid.NewGuid().ToString("N"));Directory.CreateDirectory(p);File.WriteAllText(Path.Combine(p,"bad.cache"),new string('X',90));
                var s=new Server();Assert(!Success(Run(Api(p,s)))&&s.Requests==0,"invalid cache");
            });
            Case("missing cache is rejected before any request",delegate{
                var s=new Server();Assert(!Success(Run(Api(Path.Combine(fixtures,"does-not-exist"),s)))&&s.Requests==0,"missing cache");
            });
            string digest;using(var sha=SHA256.Create())digest=Hex(sha.ComputeHash(File.ReadAllBytes(core)));
            File.WriteAllText(args[2],new JavaScriptSerializer().Serialize(new{passed=true,tests=passed,actualGuardSha256=digest,credentials="synthetic only",realNetworkRequests=0,windowsPowerActions=0,windowsE2eTested=false}),Encoding.UTF8);
            return 0;
        }catch(Exception ex){while(ex is TargetInvocationException&&ex.InnerException!=null)ex=ex.InnerException;Console.Error.WriteLine("FAIL: "+ex.GetType().Name+": "+ex.Message);return 1;}
    }
}
