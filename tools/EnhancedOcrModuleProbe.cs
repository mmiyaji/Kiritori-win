using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;

internal static class EnhancedOcrModuleProbe
{
    private const BindingFlags All = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static void Need(bool b, string message) { if (!b) throw new InvalidOperationException(message); }
    private static Task Invoke(Type module, string method, params object[] args) => (Task)module.GetMethod(method, All).Invoke(null, args);
    private static void Complete(Task task) => task.GetAwaiter().GetResult();
    private static void ExpectFailure(Task task)
    {
        try { Complete(task); } catch (Exception) { return; }
        throw new InvalidOperationException("Expected failure did not occur.");
    }

    public static int Main(string[] a)
    {
        try
        {
            Need(a.Length == 3, "app exe, exact ZIP, synthetic PNG are required.");
            Environment.SetEnvironmentVariable("KIRITORI_PORTABLE", "1");
            var assembly = Assembly.LoadFrom(Path.GetFullPath(a[0]));
            var module = assembly.GetType("Kiritori.Services.Ocr.EnhancedOcrModule", true);
            var root = (string)module.GetProperty("ActiveDir", All).GetValue(null);
            Need(root.StartsWith(AppDomain.CurrentDomain.BaseDirectory, StringComparison.OrdinalIgnoreCase), "Unsafe test storage.");
            Need(!Directory.Exists(root), "Test requires an empty portable directory.");
            using (var bmp = new Bitmap(a[2]))
            {
                ExpectFailure(Invoke(module, "RecognizeAsync", bmp, false));
                Complete(Invoke(module, "InstallAsync", a[1]));
                Need((bool)module.GetProperty("IsPresent", All).GetValue(null), "Module not visible after install.");
                var watch = Stopwatch.StartNew();
                var recognition = Invoke(module, "RecognizeAsync", bmp, false);
                Complete(recognition);
                var result = recognition.GetType().GetProperty("Result").GetValue(recognition);
                string text = (string)result.GetType().GetProperty("Text").GetValue(result);
                Console.WriteLine("PASS verified import + actual OCR " + watch.ElapsedMilliseconds + "ms");
                Need(text.Contains("Windows OCR 123") && text.Contains("https://example.org/a?b=12&c=3"), "Expected mixed/URL lines missing.");
                string bad = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "invalid-test.zip");
                File.WriteAllText(bad, "invalid");
                ExpectFailure(Invoke(module, "InstallAsync", bad));
                Complete(Invoke(module, "RecognizeAsync", bmp, false));
                Console.WriteLine("PASS wrong archive rejected; existing install preserved");
                string extra = Path.Combine(root, "unexpected.dll");
                File.WriteAllText(extra, "test");
                ExpectFailure(Invoke(module, "RecognizeAsync", bmp, false));
                File.Delete(extra);
                string executable = Path.Combine(root, "Kiritori.Ocr.Worker.exe");
                using (var stream = File.Open(executable, FileMode.Open, FileAccess.Write)) { stream.Position = stream.Length - 1; stream.WriteByte(0x42); }
                ExpectFailure(Invoke(module, "RecognizeAsync", bmp, false));
                Complete(Invoke(module, "InstallAsync", a[1]));
                Complete(Invoke(module, "RecognizeAsync", bmp, false));
                Console.WriteLine("PASS unexpected file and tampered worker rejected; reinstall repaired");
                Complete(Invoke(module, "UninstallAsync"));
                Need(!(bool)module.GetProperty("IsPresent", All).GetValue(null), "Module still present after uninstall.");
                var service = assembly.CreateInstance("Kiritori.Services.Ocr.OcrService");
                var provider = service.GetType().GetMethod("Get").Invoke(service, new object[] { null });
                Need((string)provider.GetType().GetProperty("Name").GetValue(provider) == "Windows OCR", "Default provider changed.");
                Console.WriteLine("PASS uninstall; Windows OCR remains default");
            }
            return 0;
        }
        catch (Exception error) { Console.WriteLine("FAIL " + error.GetBaseException()); return 1; }
    }
}
