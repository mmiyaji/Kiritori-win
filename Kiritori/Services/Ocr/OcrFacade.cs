using System;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Kiritori.Services.Ocr;

namespace Kiritori.Services.Ocr
{
    public static class OcrFacade
    {
        /// <summary>
        /// 任意の Bitmap をOCRして結果文字列を返す。
        /// Settings から言語を取得し、必要ならクリップボードへもコピー。
        /// </summary>
        public static Task<string> RunAsync(Bitmap src, bool copyToClipboard = false, bool preprocess = true)
        {
            return RunAsync(src, copyToClipboard, preprocess, null);
        }

        public static async Task<string> RunAsync(Bitmap src, bool copyToClipboard, bool preprocess, string languageOverride)
        {
            if (src == null) return string.Empty;
            string setting = languageOverride ?? Properties.Settings.Default["OcrLanguage"] as string;
            var provider = new OcrService().Get(null);
            // Callers already hold an owned snapshot until OCR completes.
            // The provider handles preparation on a background worker.
            var result = await provider.RecognizeAsync(src, new OcrOptions
            {
                LanguageTag = setting,
                Preprocess = preprocess
            }).ConfigureAwait(false);
            string text = result?.Text ?? string.Empty;
            if (copyToClipboard && !string.IsNullOrWhiteSpace(text))
                await CopyTextToClipboardAsync(text).ConfigureAwait(false);
            return text;
        }

        internal static Task CopyTextToClipboardAsync(string text)
        {
            var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var thread = new Thread(() =>
            {
                try
                {
                    Clipboard.SetText(text);
                    completion.SetResult(true);
                }
                catch (Exception ex)
                {
                    completion.SetException(ex);
                }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            return completion.Task;
        }
    }
}
