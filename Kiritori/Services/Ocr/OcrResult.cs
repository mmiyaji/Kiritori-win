using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Kiritori.Services.Ocr
{

    public sealed class OcrResult
    {
        public string Text { get; set; } = "";
        public string LanguageTag { get; set; }
        public string UnformattedText { get; set; } = "";
        // オプション（null の可能性あり）
        public List<OcrWordBox> Words { get; set; } // may be null
        // Native reading order for word-level selection; not populated by providers
        // that do not offer reliable word coordinates.
        internal IReadOnlyList<OcrTextLine> SelectionLines { get; set; }
        internal bool SelectionHorizontal { get; set; } = true;
    }
    public sealed class OcrWordBox
    {
        public string Text { get; set; } = "";
        public Rectangle Bounds { get; set; }
    }
}
