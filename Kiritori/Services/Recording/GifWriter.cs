using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.Serialization;

namespace Kiritori.Services.Recording
{
    public static class GifWriter
    {
        private const int PropertyTagFrameDelay = 0x5100; // LONG[frameCount], 1/100 sec
        private const int PropertyTagLoopCount = 0x5101; // SHORT, 0 = infinite
        private static ImageCodecInfo _gifEncoder;

        public static void SaveAnimatedGif(IList<Bitmap> frames, IList<int> delaysCs, string outPath, bool loopForever)
        {
            if (frames == null || frames.Count == 0) throw new ArgumentException("frames empty");
            if (delaysCs == null || delaysCs.Count != frames.Count) throw new ArgumentException("delays length mismatch");
            string destination = Path.GetFullPath(outPath);
            string directory = Path.GetDirectoryName(destination);
            Directory.CreateDirectory(directory);
            ImageCodecInfo gifEnc = GetEncoder(ImageFormat.Gif);
            if (gifEnc == null) throw new InvalidOperationException("GIF encoder not found");

            // GDI+ writes the first frame before SaveAdd/Flush can report failure.
            // Keep incomplete output private and never truncate an existing recording.
            string temporary = Path.Combine(directory, ".kiritori-gif-" + Guid.NewGuid().ToString("N") + ".tmp");
            bool ownsTemporary = false;
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
                {
                    ownsTemporary = true;
                    Encode(frames, delaysCs, stream, loopForever, gifEnc);
                }
                if (File.Exists(destination)) File.Replace(temporary, destination, null);
                else File.Move(temporary, destination);
                ownsTemporary = false;
            }
            finally
            {
                if (ownsTemporary)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { /* Preserve the original encoding error. */ }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private static void Encode(IList<Bitmap> frames, IList<int> delaysCs, Stream output,
            bool loopForever, ImageCodecInfo gifEnc)
        {
            using (Bitmap first = (Bitmap)frames[0].Clone())
            {
                SetPropertyItem(first, PropertyTagLoopCount, 3, BitConverter.GetBytes((short)(loopForever ? 0 : 1)));

                byte[] delayBytes = new byte[4 * delaysCs.Count];
                for (int i = 0; i < delaysCs.Count; i++)
                {
                    int cs = Math.Min(ushort.MaxValue, Math.Max(2, delaysCs[i]));
                    Buffer.BlockCopy(BitConverter.GetBytes(cs), 0, delayBytes, i * 4, 4);
                }
                SetPropertyItem(first, PropertyTagFrameDelay, 4, delayBytes);

                using (var start = SaveFlag(EncoderValue.MultiFrame))
                    first.Save(output, gifEnc, start);
                using (var append = SaveFlag(EncoderValue.FrameDimensionTime))
                {
                    for (int i = 1; i < frames.Count; i++)
                    {
                        using (Bitmap frame = (Bitmap)frames[i].Clone())
                            first.SaveAdd(frame, append);
                    }
                }
                using (var flush = SaveFlag(EncoderValue.Flush))
                    first.SaveAdd(flush);
            }
        }

        private static EncoderParameters SaveFlag(EncoderValue value)
        {
            var parameters = new EncoderParameters(1);
            parameters.Param[0] = new EncoderParameter(Encoder.SaveFlag, (long)value);
            return parameters;
        }

        private static void SetPropertyItem(Image img, int id, short type, byte[] value)
        {
            // PropertyItemはnewできないので未初期化インスタンスを作る
            PropertyItem pi = (PropertyItem)FormatterServices.GetUninitializedObject(typeof(PropertyItem));
            pi.Id = id;
            pi.Type = type;
            pi.Len = value != null ? value.Length : 0;
            pi.Value = value;
            img.SetPropertyItem(pi);
        }

        private static ImageCodecInfo GetEncoder(ImageFormat fmt)
        {
            if (_gifEncoder != null && _gifEncoder.FormatID == fmt.Guid) return _gifEncoder;
            ImageCodecInfo[] encs = ImageCodecInfo.GetImageEncoders();
            for (int i = 0; i < encs.Length; i++)
                if (encs[i].FormatID == fmt.Guid) { _gifEncoder = encs[i]; return _gifEncoder; }
            return null;
        }
    }
}
