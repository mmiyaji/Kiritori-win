using System;
using System.Diagnostics;
using System.IO;
using System.Linq.Expressions;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

internal static class OcrDownloadProbe
{
    const BindingFlags All=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static;
    static void Need(bool v,string m){if(!v)throw new InvalidOperationException(m);}
    static object Package(Type module)=>module.GetField("Package",All).GetValue(null);
    static void Done(Task task)=>task.GetAwaiter().GetResult();
    static Task Invoke(object p, MethodInfo m, params object[] args)=>(Task)m.Invoke(p,args);
    static void Failure(Task t, Type expected=null)
    {
        try{Done(t);}catch(Exception ex){if(expected!=null)Need(expected.IsInstanceOfType(ex),ex.ToString());return;}
        throw new InvalidOperationException("Expected failure");
    }

    static Delegate Transfer(Type type, Action<Stream,CancellationToken> transfer)
    {
        var args=type.GetMethod("Invoke").GetParameters();
        var a=Expression.Parameter(args[0].ParameterType);
        var b=Expression.Parameter(args[1].ParameterType);
        var c=Expression.Parameter(args[2].ParameterType);
        return Expression.Lambda(type,Expression.Invoke(Expression.Constant(transfer),a,c),a,b,c).Compile();
    }

    static void NoPartial(object package)
    {
        var dir=(string)package.GetType().GetProperty("BaseDir",All).GetValue(package);
        Need(!Directory.Exists(dir)||Directory.GetFiles(dir,"download-*.zip").Length==0,"Partial download remains");
        Need(!Directory.Exists(dir)||Directory.GetDirectories(dir,"stage-*").Length==0,"Staging remains");
    }

    static void LoopbackTransfer(string archive, Stream output, CancellationToken ct, MethodInfo bounded)
    {
        var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
        int port=((IPEndPoint)listener.LocalEndpoint).Port;
        var serve=Task.Run(()=>{
            using(var client=listener.AcceptTcpClient())
            using(var network=client.GetStream())
            using(var input=File.OpenRead(archive))
            {
                int seen=0;
                for(;seen<8192;seen++){
                    int ch=network.ReadByte();if(ch<0)throw new IOException("Request ended.");
                    if(ch==10){if(seen>0&&previousLineEmpty){break;}previousLineEmpty=true;}
                    else if(ch!=13)previousLineEmpty=false;
                }
                byte[] header=Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: "+input.Length+"\r\nConnection: close\r\n\r\n");
                network.Write(header,0,header.Length);input.CopyTo(network);
            }
        });
        try{
            var request=(HttpWebRequest)WebRequest.Create("http://127.0.0.1:"+port+"/package.zip");
            request.Proxy=null;request.Timeout=20000;request.ReadWriteTimeout=20000;
            using(ct.Register(request.Abort))
            using(var response=(HttpWebResponse)request.GetResponse())
            using(var input=response.GetResponseStream()){
                long size=new FileInfo(archive).Length;
                Need(response.ContentLength==size,"Unexpected local length");
                bounded.Invoke(null,new object[]{input,output,size,null,ct,TimeSpan.FromMinutes(3)});
            }
            Done(serve);
        }finally{listener.Stop();}
    }
    static bool previousLineEmpty;

    static int Main(string[] a)
    {
        try{
            Need(a.Length==4,"app path, Paddle ZIP, GLM ZIP, mode");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            var asm=Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var manager=asm.GetType("Kiritori.Services.Extensions.ExtensionsManager",true);
            var bounded=manager.GetMethod("CopyBoundedWithDeadline",All);
            var validate=manager.GetMethod("IsOfficialReleaseUri",All);
            foreach(string bad in new[]{"http://github.com/mmiyaji/Kiritori-win/releases/download/tag/file.zip","https://github.com:8443/mmiyaji/Kiritori-win/releases/download/tag/file.zip","https://github.com/another/repo/releases/download/tag/file.zip","https://attacker.example/mmiyaji/Kiritori-win/releases/download/tag/file.zip","https://github.com/mmiyaji/Kiritori-win/releases/download/tag/file.zip?x=1"})
                Need(!(bool)validate.Invoke(null,new object[]{new Uri(bad)}),"Bad URI allowed");
            Need((bool)validate.Invoke(null,new object[]{new Uri("https://github.com/mmiyaji/Kiritori-win/releases/download/tag/file.zip")}),"Official URI rejected");
            Console.WriteLine("PASS strict initial release URL policy");
            foreach(int index in new[]{1,2}){
                var type=asm.GetType("Kiritori.Services.Ocr."+(index==1?"EnhancedOcrModule":"GlmOcrModule"),true);
                var package=Package(type);var packageType=package.GetType();
                var install=packageType.GetMethod("DownloadAndInstallCoreAsync",All);
                var actionType=install.GetParameters()[2].ParameterType;
                var uri=(Uri)packageType.GetProperty("ReleaseUri",All).GetValue(package);
                long size=(long)packageType.GetProperty("ArchiveSize",All).GetValue(package);
                Need(size==new FileInfo(a[index]).Length,"Embedded size mismatch");
                Need(uri.AbsolutePath.EndsWith("/"+Path.GetFileName(a[index])),"Asset name mismatch");
                var root=(string)packageType.GetProperty("ActiveDir",All).GetValue(package);
                Need(root.StartsWith(AppDomain.CurrentDomain.BaseDirectory,StringComparison.OrdinalIgnoreCase),"Unsafe QA root");
                Need(!Directory.Exists(root),"Test root must be isolated");
                if(a[3]=="network"){
                    // The current version is intentionally unpublished, so exercise the
                    // actual production HTTPS endpoint and verify clean failure.
                    Failure(Invoke(package,packageType.GetMethod("DownloadAndInstallAsync",All),null,CancellationToken.None));
                    NoPartial(package);Need(!Directory.Exists(root),"Failed release download activated");
                    Console.WriteLine("PASS unpublished HTTPS release failed cleanly: "+uri);
                    continue;
                }
                string path=a[index];
                var watch=Stopwatch.StartNew();
                previousLineEmpty=false;
                Done(Invoke(package,install,null,CancellationToken.None,Transfer(actionType,(output,ct)=>LoopbackTransfer(path,output,ct,bounded))));
                Need(Directory.Exists(root),"Downloaded package not activated");
                NoPartial(package);
                Console.WriteLine("PASS loopback HTTP full pinned transfer + install "+size+" bytes in "+watch.ElapsedMilliseconds+"ms");
                var file=Directory.GetFiles(root)[0];
                var before=File.GetLastWriteTimeUtc(file);
                Failure(Invoke(package,install,null,CancellationToken.None,Transfer(actionType,(output,ct)=>output.WriteByte(1))));
                NoPartial(package);
                Need(File.Exists(file)&&File.GetLastWriteTimeUtc(file)==before,"Short download damaged prior installation");
                using(var cts=new CancellationTokenSource()){
                    Failure(Invoke(package,install,null,cts.Token,Transfer(actionType,(output,ct)=>{
                        output.WriteByte(7);cts.Cancel();ct.ThrowIfCancellationRequested();
                    })),typeof(OperationCanceledException));
                }
                NoPartial(package);Need(File.Exists(file)&&File.GetLastWriteTimeUtc(file)==before,"Canceled download damaged prior installation");
                // Corrupt single byte while preserving full expected length; Paddle only
                // avoids needlessly rereading the 1.5 GB archive for the same code path.
                if(index==1){
                    Failure(Invoke(package,install,null,CancellationToken.None,Transfer(actionType,(output,ct)=>{
                        using(var f=File.OpenRead(path)){int b=f.ReadByte();output.WriteByte((byte)(b^1));f.CopyTo(output);}
                    })));
                    NoPartial(package);Need(File.Exists(file)&&File.GetLastWriteTimeUtc(file)==before,"Corrupt download damaged prior installation");
                    using(var cts=new CancellationTokenSource())
                    {
                        var progressType=manager.GetNestedType("DownloadProgress",All);
                        var param=Expression.Parameter(progressType);
                        var condition=Expression.Equal(Expression.Field(param,"Phase"),Expression.Constant("activate"));
                        var cancel=Expression.Call(Expression.Constant(cts),typeof(CancellationTokenSource).GetMethod("Cancel",Type.EmptyTypes));
                        var callback=Expression.Lambda(typeof(Action<>).MakeGenericType(progressType),Expression.IfThen(condition,cancel),param).Compile();
                        var reporter=Activator.CreateInstance(manager.GetNestedType("InlineProgress`1",All).MakeGenericType(progressType),All,null,new object[]{callback},null);
                        Failure(Invoke(package,install,reporter,cts.Token,Transfer(actionType,(output,ct)=>{
                            using(var f=File.OpenRead(path))f.CopyTo(output);
                        })),typeof(OperationCanceledException));
                    }
                    NoPartial(package);Need(File.Exists(file)&&File.GetLastWriteTimeUtc(file)==before,"Late cancel damaged prior installation");
                    Console.WriteLine("PASS cancel at activation preserves earlier verified module");
                }
                if(index==1)
                {
                    // Simulate two historical *embedded* pin identities and an
                    // unknown directory in the isolated probe, never the user's data.
                    var expected=packageType.GetField("Expected",All).GetValue(package);
                    var current=expected.GetType().GetProperty("Value").GetValue(expected);
                    var pinType=current.GetType();
                    var known=Activator.CreateInstance(pinType,true);
                    var altered=Activator.CreateInstance(pinType,true);
                    foreach(var oldPin in new[]{known,altered})
                    {
                        foreach(var prop in pinType.GetProperties(All))prop.SetValue(oldPin,prop.GetValue(current));
                        pinType.GetProperty("Version",All).SetValue(oldPin,"0.9.0");
                    }
                    string oldSha=new string('a',64), alteredSha=new string('b',64);
                    pinType.GetProperty("ArchiveSha",All).SetValue(known,oldSha);
                    pinType.GetProperty("ArchiveSha",All).SetValue(altered,alteredSha);
                    var array=Array.CreateInstance(pinType,2);array.SetValue(known,0);array.SetValue(altered,1);
                    var lazyType=typeof(Lazy<>).MakeGenericType(array.GetType());
                    var getter=Expression.Lambda(typeof(Func<>).MakeGenericType(array.GetType()),Expression.Constant(array,array.GetType())).Compile();
                    packageType.GetField("Historical",All).SetValue(package,Activator.CreateInstance(lazyType,new object[]{getter}));
                    string parent=Path.GetDirectoryName(root), old=Path.Combine(parent,oldSha), modified=Path.Combine(parent,alteredSha), unknown=Path.Combine(parent,new string('c',64));
                    foreach(var dir in new[]{old,modified,unknown})
                    {
                        Directory.CreateDirectory(dir);
                        foreach(string entry in Directory.GetFiles(root,"*",SearchOption.AllDirectories))
                        {
                            string relative=entry.Substring(root.Length+1),dest=Path.Combine(dir,relative);
                            Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(entry,dest);
                        }
                    }
                    File.WriteAllText(Path.Combine(modified,"user-added.txt"),"retain");
                    Need((string)packageType.GetProperty("PreviousVersion",All).GetValue(package)=="0.9.0","Previous version not visible");
                    // Failed transfer must leave both previous generations.
                    Failure(Invoke(package,install,null,CancellationToken.None,Transfer(actionType,(o,ct)=>o.WriteByte(0))));
                    Need(Directory.Exists(old)&&Directory.Exists(modified)&&Directory.Exists(unknown),"Failure pruned prior payload");
                    Done(Invoke(package,install,null,CancellationToken.None,Transfer(actionType,(o,ct)=>{using(var f=File.OpenRead(path))f.CopyTo(o);})));
                    Need(!Directory.Exists(old)&&Directory.Exists(modified)&&Directory.Exists(unknown),"Known-only historical cleanup failed");
                    Need(File.ReadAllText(Path.Combine(modified,"user-added.txt"))=="retain","Unknown file removed");
                    Console.WriteLine("PASS update prunes only exactly pinned historical generation; unknown/tampered retained");
                    Directory.CreateDirectory(old);
                    foreach(string entry in Directory.GetFiles(root,"*",SearchOption.AllDirectories))
                    {
                        string relative=entry.Substring(root.Length+1),dest=Path.Combine(old,relative);
                        Directory.CreateDirectory(Path.GetDirectoryName(dest));File.Copy(entry,dest);
                    }
                }
                Console.WriteLine("PASS partial, canceled and invalid archive unchanged prior generation");
                Done(Invoke(package,packageType.GetMethod("UninstallAsync",All)));
                Need(!Directory.Exists(root),"Uninstall failed");
                if(index==1){
                    Need(!Directory.Exists(Path.Combine(Path.GetDirectoryName(root),new string('a',64))),"Uninstall left verified historical package");
                    Need(Directory.Exists(Path.Combine(Path.GetDirectoryName(root),new string('b',64))),"Uninstall removed unknown content");
                    Console.WriteLine("PASS explicit uninstall removes verified previous package but preserves modified content");
                }
            }
            return 0;
        }catch(Exception ex){Console.WriteLine("FAIL "+ex.GetBaseException());return 1;}
    }
}
