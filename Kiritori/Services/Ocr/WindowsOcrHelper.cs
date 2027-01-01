using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

// 参照: Windows.winmd（Windows 10 SDK）
// using Windows.Globalization;
// using Windows.Media.Ocr;
using Windows.Globalization;
using Windows.Media.Ocr;

namespace Kiritori.Services.Ocr
{
    internal static class WindowsOcrHelper
    {
        /// <summary>利用可能な OCR 言語の BCP-47 タグ一覧（例: "ja", "en-US"）</summary>
        public static IReadOnlyList<string> GetAvailableLanguageTags()
        {
            try
            {
                // OcrEngine.AvailableRecognizerLanguages は IReadOnlyList<Language>
                var langs = OcrEngine.AvailableRecognizerLanguages;
                var list = new List<string>(langs.Count);
                foreach (var l in langs)
                {
                    // Language.Tag は BCP-47
                    list.Add(l.LanguageTag);
                }
                return list;
            }
            catch
            {
                return Array.Empty<string>();
            }
        }

        /// <summary>表示名（"日本語 (ja)" など）に整形。</summary>
        public static string ToDisplay(string tag)
        {
            try
            {
                var lang = new Language(tag);
                var native = lang.NativeName;  // 現地語表記
                if (string.IsNullOrEmpty(native)) native = lang.DisplayName; // 英語名
                return string.Format("{0} ({1})", native, lang.LanguageTag);
            }
            catch
            {
                return tag;
            }
        }

    }
}
