using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace Kiritori.Helpers
{
    // .NET Framework 4.8 has no ProcessStartInfo.StandardInputEncoding.
    // Serialize the short override across binary-input process starts.
    internal static class BinaryProcessInput
    {
        private static readonly object StartSync = new object();

        internal static bool Start(Process process)
        {
            if (process == null) throw new ArgumentNullException(nameof(process));
            if (!process.StartInfo.RedirectStandardInput) throw new ArgumentException("Binary input must be redirected.", nameof(process));
            lock (StartSync)
            {
                // Process.Start constructs a StreamWriter with Console.InputEncoding
                // and AutoFlush=true, which can write a BOM before BaseStream is
                // exposed. A binary BGRA pipe must start with the first pixel byte.
                // Keep the original code page, and restore the console encoding even
                // if native process creation throws. No OS code-page change is needed.
                var original = Console.InputEncoding;
                if (original.GetPreamble().Length == 0) return process.Start();
                Encoding binary;
                switch (original.CodePage)
                {
                    case 65001: binary = new UTF8Encoding(false); break;
                    case 1200: binary = new UnicodeEncoding(false, false); break;
                    case 1201: binary = new UnicodeEncoding(true, false); break;
                    case 12000: binary = new UTF32Encoding(false, false); break;
                    case 12001: binary = new UTF32Encoding(true, false); break;
                    default: throw new IOException("Cannot start a binary input pipe with this console encoding.");
                }
                try
                {
                    Console.InputEncoding = binary;
                    return process.Start();
                }
                finally { Console.InputEncoding = original; }
            }
        }

    }
}
