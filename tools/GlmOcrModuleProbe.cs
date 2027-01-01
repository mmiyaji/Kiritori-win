using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

internal static class GlmOcrModuleProbe
{
    const BindingFlags All=BindingFlags.Static|BindingFlags.Public|BindingFlags.NonPublic;
    static void Need(bool b,string message){if(!b)throw new InvalidOperationException(message);}
    static Task Call(Type t,string name,params object[] a)=>(Task)t.GetMethod(name,All).Invoke(null,a);
    static void Complete(Task t)=>t.GetAwaiter().GetResult();
    static void Failure(Task t){try{Complete(t);}catch{return;}throw new InvalidOperationException("Expected failure");}
    static string ReadText(Task t){Complete(t);var r=t.GetType().GetProperty("Result").GetValue(t);Need(r.GetType().GetProperty("Words").GetValue(r)==null,"Invented word boxes");return (string)r.GetType().GetProperty("Text").GetValue(r);}
    static int Main(string[] a)
    {
        try
        {
            Need(a.Length==4,"app ZIP image mode");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE","1");
            var asm=Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var module=asm.GetType("Kiritori.Services.Ocr.GlmOcrModule",true);
            var root=(string)module.GetProperty("ActiveDir",All).GetValue(null);
            Need(root.StartsWith(AppDomain.CurrentDomain.BaseDirectory,StringComparison.OrdinalIgnoreCase),"Unsafe isolated root");
            Need(!Directory.Exists(root),"Expected empty test root");
            using(var bmp=new Bitmap(a[2]))
            {
                Failure(Call(module,"RecognizeAsync",bmp,true));
                var watch=Stopwatch.StartNew();Complete(Call(module,"InstallAsync",a[1]));
                Console.WriteLine("PASS verified install "+watch.ElapsedMilliseconds+"ms");
                bool cpu=a[3]=="cpu";
                watch.Restart();
                string text=ReadText(Call(module,"RecognizeAsync",bmp,cpu));
                Need(text.Contains("Windows OCR 123")&&text.Contains("https://example.org/a?b=12&c=3"),"Expected text absent");
                Console.WriteLine("PASS actual "+a[3]+" recognition "+watch.ElapsedMilliseconds+"ms");
                File.WriteAllText(Path.Combine(root,"unexpected.dll"),"invalid");
                Failure(Call(module,"RecognizeAsync",bmp,cpu));
                File.Delete(Path.Combine(root,"unexpected.dll"));
                string model=Path.Combine(root,"models","GLM-OCR-Q8_0.gguf");
                string swapped=model+".missing";File.Move(model,swapped);
                try{Failure(Call(module,"RecognizeAsync",bmp,cpu));}finally{File.Move(swapped,model);}
                Console.WriteLine("PASS extra/missing files fail before native process launch");
                string bad=Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"wrong.zip");File.WriteAllText(bad,"invalid");
                Failure(Call(module,"InstallAsync",bad));
                Need((bool)module.GetProperty("IsPresent",All).GetValue(null),"Previous module lost");
                Complete(Call(module,"UninstallAsync"));
                Need(!(bool)module.GetProperty("IsPresent",All).GetValue(null),"Uninstall failed");
                var service=asm.CreateInstance("Kiritori.Services.Ocr.OcrService");
                var provider=service.GetType().GetMethod("Get").Invoke(service,new object[]{null});
                Need((string)provider.GetType().GetProperty("Name").GetValue(provider)=="Windows OCR","Default changed");
                Console.WriteLine("PASS uninstall and unchanged default");
            }
            return 0;
        }catch(Exception ex){Console.WriteLine("FAIL "+ex.GetBaseException());return 1;}
    }
}
