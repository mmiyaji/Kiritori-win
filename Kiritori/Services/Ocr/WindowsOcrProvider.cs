using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;

namespace Kiritori.Services.Ocr
{
    public sealed class WindowsOcrProvider : IOcrProvider
    {
        public string Name { get { return "Windows OCR"; } }
        public bool IsAvailable() { return true; }

        /// <summary>インストール済みの OCR 言語（BCP-47）一覧（例: "ja", "en-US"）</summary>
        public string[] GetSupportedLanguages()
        {
            try
            {
                return OcrEngine.AvailableRecognizerLanguages
                                .Select(l => l.LanguageTag)
                                .ToArray();
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        public async Task<OcrResult> RecognizeAsync(Bitmap bmp, OcrOptions opt)
        {
            if (bmp == null) throw new ArgumentNullException(nameof(bmp));

            Bitmap working = null;
            SoftwareBitmap swb = null;
            try
            {
                // Windows rejects images whose width or height exceeds its runtime limit.
                // Preserve detail when upscaling small text; fit oversized inputs even when
                // optional preprocessing is off, instead of handing the engine an invalid bitmap.
                Size target = GetRecognitionSize(bmp.Size, opt != null && opt.Preprocess, (int)OcrEngine.MaxImageDimension);
                working = target == bmp.Size ? (Bitmap)bmp.Clone() : ResizeForRecognition(bmp, target);

                // 2) SoftwareBitmap 化
                swb = await ToSoftwareBitmapAsync(working).ConfigureAwait(false);

                // 3) OCR エンジン作成
                //    希望言語（空/auto/未指定可）→ 最適タグ決定 → TryCreate
                string requestedTag = (opt != null ? opt.LanguageTag : null);
                string resolvedTag;
                var engine = TryCreateEngineWithFallback(requestedTag, out resolvedTag);
                if (engine == null)
                    throw new InvalidOperationException("Windows OCR engine is not available (no installed languages).");

                // 4) OCR 実行
                var native = await engine.RecognizeAsync(swb).AsTask().ConfigureAwait(false);

                // 5) テキスト整形（行単位で単語を結合 → 正規化）
                string text = "";
                if (native.Lines != null)
                {
                    var sb = new StringBuilder();
                    foreach (var line in native.Lines)
                    {
                        string lineText = string.Join(" ", line.Words.Select(w => w.Text));
                        lineText = NormalizeOcrText(lineText);
                        sb.AppendLine(lineText);
                    }
                    text = sb.ToString().TrimEnd();
                }

                // 6) バウンディングボックス（必要時）。前処理拡大を元倍率に補正
                List<OcrWordBox> words = null;
                if (opt != null && opt.ReturnWithBoundingBoxes && native.Lines != null)
                {
                    double toSourceX = (double)bmp.Width / working.Width;
                    double toSourceY = (double)bmp.Height / working.Height;
                    words = native.Lines
                        .SelectMany(l => l.Words)
                        .Select(w =>
                        {
                            var rect = w.BoundingRect;
                            int left = Math.Max(0, Math.Min(bmp.Width - 1, (int)Math.Round(rect.X * toSourceX)));
                            int top = Math.Max(0, Math.Min(bmp.Height - 1, (int)Math.Round(rect.Y * toSourceY)));
                            int right = Math.Max(left + 1, Math.Min(bmp.Width, (int)Math.Round((rect.X + rect.Width) * toSourceX)));
                            int bottom = Math.Max(top + 1, Math.Min(bmp.Height, (int)Math.Round((rect.Y + rect.Height) * toSourceY)));

                            return new OcrWordBox
                            {
                                Text = w.Text,
                                Bounds = Rectangle.FromLTRB(left, top, right, bottom)
                            };
                        })
                        .ToList();
                }

                // 任意：ここで requestedTag と resolvedTag が異なる場合はログを出すと親切
                // if (!string.Equals(NormalizeTag(requestedTag), NormalizeTag(resolvedTag), StringComparison.OrdinalIgnoreCase))
                //     AppLog.Info($"[OCR] Language fallback: {requestedTag ?? "auto"} → {resolvedTag}");

                return new OcrResult { Text = text, Words = words };
            }
            finally
            {
                // 解放順：swb → working
                if (swb != null) swb.Dispose();
                if (working != null) working.Dispose();
            }
        }

        // ===== 内部ユーティリティ =====

        /// <summary>
        /// 希望タグ（null/""/"auto"可）から最適言語を解決し、OcrEngine を生成。
        /// 優先度: exact → 同一2文字言語 → CurrentUICulture → 英語 → 一覧先頭 → UserProfileLanguages
        /// </summary>
        private static OcrEngine TryCreateEngineWithFallback(string preferredOrAuto, out string resolvedTag)
        {
            resolvedTag = null;

            // まずはインストール済み一覧
            string[] available;
            try
            {
                available = OcrEngine.AvailableRecognizerLanguages.Select(l => l.LanguageTag).ToArray();
            }
            catch
            {
                available = Array.Empty<string>();
            }

            // 1) 明示指定があれば最適化（"auto" や空は無視）
            string picked = PickBestTag(preferredOrAuto, available);
            if (!string.IsNullOrEmpty(picked))
            {
                var eng = OcrEngine.TryCreateFromLanguage(new Language(picked));
                if (eng != null)
                {
                    resolvedTag = picked;
                    return eng;
                }
            }

            // 2) ユーザープロファイル言語
            var fromProfile = OcrEngine.TryCreateFromUserProfileLanguages();
            if (fromProfile != null)
            {
                // どのタグが選ばれたかは API から直接は取れないので、代表として UI 言語等を入れる
                // 必要なら AvailableRecognizerLanguages との交差で推定してもOK
                resolvedTag = GuessFromProfileOrUi(available);
                return fromProfile;
            }

            // 3) 一覧から最後の砦（先頭）
            if (available.Length > 0)
            {
                var eng = OcrEngine.TryCreateFromLanguage(new Language(available[0]));
                if (eng != null)
                {
                    resolvedTag = available[0];
                    return eng;
                }
            }

            // すべて失敗
            return null;
        }

        /// <summary>希望タグとインストール済みから最適タグを選ぶ。</summary>
        private static string PickBestTag(string preferredOrAuto, string[] available)
        {
            if (available == null || available.Length == 0) return null;

            var pref = (preferredOrAuto ?? "").Trim();
            if (string.Equals(pref, "auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(pref))
            {
                // auto の場合は UI 言語 → 英語 → 先頭
                var ui = ToIso(System.Globalization.CultureInfo.CurrentUICulture.Name);
                var fromUi = available.FirstOrDefault(t => string.Equals(ToIso(t), ui, StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(fromUi)) return fromUi;

                var en = available.FirstOrDefault(t => string.Equals(ToIso(t), "en", StringComparison.OrdinalIgnoreCase));
                if (!string.IsNullOrEmpty(en)) return en;

                return available[0];
            }

            // 1) 完全一致
            var exact = available.FirstOrDefault(t => string.Equals(t, pref, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(exact)) return exact;

            // 2) 2文字コード一致
            var prefIso = ToIso(pref);
            var two = available.FirstOrDefault(t => string.Equals(ToIso(t), prefIso, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(two)) return two;

            // 3) UI 言語
            var uiIso = ToIso(System.Globalization.CultureInfo.CurrentUICulture.Name);
            var fromUi2 = available.FirstOrDefault(t => string.Equals(ToIso(t), uiIso, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(fromUi2)) return fromUi2;

            // 4) 英語
            var en2 = available.FirstOrDefault(t => string.Equals(ToIso(t), "en", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(en2)) return en2;

            // 5) 先頭
            return available[0];
        }

        private static string GuessFromProfileOrUi(string[] available)
        {
            if (available == null || available.Length == 0) return null;
            var uiIso = ToIso(System.Globalization.CultureInfo.CurrentUICulture.Name);
            var fromUi = available.FirstOrDefault(t => string.Equals(ToIso(t), uiIso, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(fromUi)) return fromUi;

            var en = available.FirstOrDefault(t => string.Equals(ToIso(t), "en", StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(en)) return en;

            return available[0];
        }

        private static string ToIso(string tagOrName)
        {
            if (string.IsNullOrEmpty(tagOrName)) return tagOrName;
            var i = tagOrName.IndexOf('-');
            return (i > 0) ? tagOrName.Substring(0, i) : tagOrName;
        }

        // ===== 前処理・画像変換・整形 =====

        private static Size GetRecognitionSize(Size source, bool preprocess, int limit)
        {
            double scale = Math.Min(preprocess ? 2d : 1d, (double)limit / Math.Max(source.Width, source.Height));
            return new Size(
                Math.Max(1, Math.Min(limit, (int)Math.Round(source.Width * scale))),
                Math.Max(1, Math.Min(limit, (int)Math.Round(source.Height * scale))));
        }

        private static Bitmap ResizeForRecognition(Bitmap src, Size target)
        {
            var output = new Bitmap(target.Width, target.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            try
            {
                using (var g = Graphics.FromImage(output))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(src, new Rectangle(Point.Empty, target));
                }
                return output;
            }
            catch
            {
                output.Dispose();
                throw;
            }
        }

        private static async Task<SoftwareBitmap> ToSoftwareBitmapAsync(Bitmap bmp)
        {
            // 中間 MemoryStream を使わず、InMemoryRandomAccessStream に直接 Save する
            using (var ras = new InMemoryRandomAccessStream())
            using (var s = ras.AsStreamForWrite())
            {
                // BMP で保存（互換性重視）: .NET の GDI+ → 直接WinRTラッパに書き込み
                bmp.Save(s, System.Drawing.Imaging.ImageFormat.Bmp);
                s.Flush();
                s.Position = 0; // 読み戻し位置を先頭に

                var dec = await BitmapDecoder.CreateAsync(ras);
                return await dec.GetSoftwareBitmapAsync(); // 呼び出し側で必要に応じて Dispose
            }
        }

        private static string NormalizeOcrText(string text)
        {
            if (string.IsNullOrEmpty(text)) return text;

            // 連続スペース → 単一スペース
            string t = System.Text.RegularExpressions.Regex.Replace(text, @"[ ]{2,}", " ");

            // 日本語の直前/直後の半角スペースを削る（ひらがな・カタカナ・CJK）
            t = System.Text.RegularExpressions.Regex.Replace(
                t, @"(?<=[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}]) ", "");
            t = System.Text.RegularExpressions.Regex.Replace(
                t, @" (?=[\p{IsHiragana}\p{IsKatakana}\p{IsCJKUnifiedIdeographs}])", "");

            return t.Trim();
        }
    }
}
