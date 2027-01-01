using System;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;

namespace Kiritori.Services.Ocr
{
    internal static class GlmOcrResponse
    {
        [DataContract] private sealed class Reply
        {
            [DataMember(Name = "choices")] public Choice[] Choices { get; set; }
        }
        [DataContract] private sealed class Choice
        {
            [DataMember(Name = "finish_reason")] public string FinishReason { get; set; }
            [DataMember(Name = "message")] public Message Message { get; set; }
        }
        [DataContract] private sealed class Message
        {
            [DataMember(Name = "content")] public string Content { get; set; }
        }
        internal static OcrResult Parse(string json)
        {
            if (string.IsNullOrEmpty(json) || json.Length > 2_000_000) throw new InvalidDataException("Invalid GLM-OCR response.");
            Reply reply;
            using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                reply = (Reply)new DataContractJsonSerializer(typeof(Reply)).ReadObject(stream);
            if (reply?.Choices == null || reply.Choices.Length != 1 || reply.Choices[0]?.FinishReason != "stop")
                throw new InvalidDataException("GLM-OCR response is incomplete or truncated.");
            string content = reply.Choices[0].Message?.Content;
            if (content == null || content.Length > 32000 ||
                content.Any(c => char.IsControl(c) && c != '\r' && c != '\n' && c != '\t'))
                throw new InvalidDataException("Invalid GLM-OCR text.");
            // Preserve spaces, indentation and characters exactly. Only normalize
            // line endings for native WinForms/clipboard. No invented word boxes.
            string text = content.Replace("\r\n", "\n").Replace("\r", "\n").Replace("\n", "\r\n");
            return new OcrResult { Text = text, UnformattedText = content, Words = null, LanguageTag = null };
        }
    }
}
