using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Windows.Foundation;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Security.Cryptography;
using Windows.Storage.Streams;

namespace LensaTerjemah
{
    /// <summary>
    /// Satu blok teks hasil OCR lengkap dengan posisi piksel fisik relatif terhadap area bingkai.
    /// </summary>
    public class OcrBlock
    {
        public string Text;
        public double X;
        public double Y;
        public double Width;
        public double Height;
        public double LineHeight;
        public int LineCount;
    }

    public class OcrOutput
    {
        public string Text;
        public string LanguageTag;
        public List<OcrBlock> Blocks;
    }

    public static class OcrService
    {
        public static List<string> GetInstalledLanguageTags()
        {
            List<string> tags = new List<string>();
            try
            {
                foreach (Language lang in OcrEngine.AvailableRecognizerLanguages)
                {
                    tags.Add(lang.LanguageTag);
                }
            }
            catch
            {
                // Abaikan jika gagal membaca daftar bahasa
            }
            return tags;
        }

        private static Language FindInstalledLanguage(string prefix)
        {
            string prefixLower = prefix.ToLowerInvariant();
            foreach (Language lang in OcrEngine.AvailableRecognizerLanguages)
            {
                string tagLower = lang.LanguageTag.ToLowerInvariant();
                if (tagLower == prefixLower || tagLower.StartsWith(prefixLower + "-"))
                {
                    return lang;
                }
            }
            return null;
        }

        private static OcrEngine CreateEngine(string langPrefix, string langDisplayName, out string activeTag)
        {
            if (string.IsNullOrEmpty(langPrefix))
            {
                OcrEngine engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine != null)
                {
                    activeTag = engine.RecognizerLanguage != null ? engine.RecognizerLanguage.LanguageTag : "Auto";
                    return engine;
                }

                List<string> avail = GetInstalledLanguageTags();
                if (avail.Count == 0)
                {
                    throw new InvalidOperationException(
                        "Belum ada paket bahasa OCR Windows yang terpasang.\n" +
                        "Pasang lewat: Settings → Time & language → Language & region → Add a language.");
                }
                throw new InvalidOperationException(
                    "Bahasa profil Windows tidak memiliki paket OCR.\n" +
                    "Bahasa OCR tersedia: " + string.Join(", ", avail) + ".\n" +
                    "Pilih salah satu bahasa tersebut di toolbar.");
            }
            else
            {
                Language lang = FindInstalledLanguage(langPrefix);
                if (lang != null)
                {
                    OcrEngine engine = OcrEngine.TryCreateFromLanguage(lang);
                    if (engine != null)
                    {
                        activeTag = lang.LanguageTag;
                        return engine;
                    }
                }

                List<string> avail = GetInstalledLanguageTags();
                string availStr = avail.Count == 0 ? "(belum ada paket OCR terpasang)" : string.Join(", ", avail);
                throw new InvalidOperationException(
                    "Paket bahasa OCR untuk " + langDisplayName + " ('" + langPrefix + "') belum terpasang di Windows.\n" +
                    "Bahasa OCR terpasang: " + availStr + ".\n" +
                    "Cara pasang: Settings → Time & language → Language & region → Add a language → pilih " + langDisplayName + ".");
            }
        }

        public static async Task<OcrOutput> RecognizeBitmapAsync(Bitmap bitmap, string langPrefix, string langDisplayName)
        {
            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
                throw new InvalidOperationException("Gambar hasil tangkapan kosong.");

            uint maxDim = OcrEngine.MaxImageDimension;
            double scale = 1.0;
            Bitmap workBmp = bitmap;
            bool ownsWorkBmp = false;

            // Jika layar beresolusi > 2600px (mis. 4K), perkecil sementara agar Windows OCR tetap jalan
            // lalu kembalikan koordinat blok ke piksel layar asli.
            if ((uint)bitmap.Width > maxDim || (uint)bitmap.Height > maxDim)
            {
                scale = Math.Min((double)maxDim / bitmap.Width, (double)maxDim / bitmap.Height);
                int nw = Math.Max(1, (int)Math.Floor(bitmap.Width * scale));
                int nh = Math.Max(1, (int)Math.Floor(bitmap.Height * scale));
                workBmp = new Bitmap(nw, nh, PixelFormat.Format32bppArgb);
                using (Graphics g = Graphics.FromImage(workBmp))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    g.DrawImage(bitmap, 0, 0, nw, nh);
                }
                ownsWorkBmp = true;
            }

            try
            {
                string activeTag;
                OcrEngine engine = CreateEngine(langPrefix, langDisplayName, out activeTag);

                // Salin piksel 32-bit BGRA ke byte[] untuk SoftwareBitmap
                int w = workBmp.Width;
                int h = workBmp.Height;
                byte[] bgra = new byte[w * h * 4];

                BitmapData data = workBmp.LockBits(
                    new Rectangle(0, 0, w, h),
                    ImageLockMode.ReadOnly,
                    PixelFormat.Format32bppArgb);
                try
                {
                    int rowBytes = w * 4;
                    for (int y = 0; y < h; y++)
                    {
                        IntPtr srcRow = IntPtr.Add(data.Scan0, y * data.Stride);
                        Marshal.Copy(srcRow, bgra, y * rowBytes, rowBytes);
                    }
                }
                finally
                {
                    workBmp.UnlockBits(data);
                }

                for (int i = 3; i < bgra.Length; i += 4)
                {
                    bgra[i] = 255;
                }

                IBuffer buffer = CryptographicBuffer.CreateFromByteArray(bgra);
                using (SoftwareBitmap softwareBitmap = SoftwareBitmap.CreateCopyFromBuffer(
                    buffer,
                    BitmapPixelFormat.Bgra8,
                    w,
                    h,
                    BitmapAlphaMode.Ignore))
                {
                    OcrResult result = await AwaitWinRt(engine.RecognizeAsync(softwareBitmap));

                    double invScale = 1.0 / scale;

                    // 1. Ekstrak setiap baris beserta bounding box pikselnya
                    List<OcrBlock> rawLines = new List<OcrBlock>();
                    foreach (OcrLine line in result.Lines)
                    {
                        string t = (line.Text ?? "").Trim();
                        if (t.Length == 0) continue;

                        double minX = double.MaxValue;
                        double minY = double.MaxValue;
                        double maxX = 0;
                        double maxY = 0;
                        bool hasBox = false;

                        foreach (OcrWord word in line.Words)
                        {
                            var r = word.BoundingRect;
                            if (r.Width <= 0 || r.Height <= 0) continue;
                            if (r.X < minX) minX = r.X;
                            if (r.Y < minY) minY = r.Y;
                            if (r.X + r.Width > maxX) maxX = r.X + r.Width;
                            if (r.Y + r.Height > maxY) maxY = r.Y + r.Height;
                            hasBox = true;
                        }

                        if (!hasBox) continue;

                        double lineH = Math.Max(8, (maxY - minY) * invScale);
                        rawLines.Add(new OcrBlock
                        {
                            Text = t,
                            X = minX * invScale,
                            Y = minY * invScale,
                            Width = Math.Max(10, (maxX - minX) * invScale),
                            Height = lineH,
                            LineHeight = lineH,
                            LineCount = 1
                        });
                    }

                    // 2. Gabungkan baris yang berdekatan & sejajar menjadi blok paragraf
                    List<OcrBlock> grouped = GroupNearbyLines(rawLines);

                    List<string> fullText = new List<string>();
                    foreach (OcrBlock b in grouped)
                    {
                        fullText.Add(b.Text);
                    }

                    return new OcrOutput
                    {
                        Text = string.Join("\n", fullText),
                        LanguageTag = activeTag,
                        Blocks = grouped
                    };
                }
            }
            finally
            {
                if (ownsWorkBmp) workBmp.Dispose();
            }
        }

        private static List<OcrBlock> GroupNearbyLines(List<OcrBlock> lines)
        {
            if (lines.Count <= 1) return lines;

            // Urutkan dari atas ke bawah, lalu kiri ke kanan
            lines.Sort((a, b) =>
            {
                int cmpY = a.Y.CompareTo(b.Y);
                return cmpY != 0 ? cmpY : a.X.CompareTo(b.X);
            });

            List<OcrBlock> blocks = new List<OcrBlock>();
            foreach (OcrBlock line in lines)
            {
                OcrBlock match = null;
                foreach (OcrBlock existing in blocks)
                {
                    double avgH = (existing.LineHeight + line.LineHeight) * 0.5;
                    double verticalGap = line.Y - (existing.Y + existing.Height);
                    double maxGap = avgH * 0.40;

                    // Hanya gabungkan jadi paragraf jika:
                    // 1. Jarak vertikal rapat (bukan baris daftar/menu yang renggang)
                    // 2. Baris atas cukup lebar seperti kalimat paragraf (bukan label/tombol pendek)
                    // 3. Tepi kiri sejajar dan ukuran huruf mirip
                    double overlapLeft = Math.Max(existing.X, line.X);
                    double overlapRight = Math.Min(existing.X + existing.Width, line.X + line.Width);
                    bool horizOverlap = overlapRight > overlapLeft;
                    bool looksLikeParagraph = existing.Width >= avgH * 6.0;
                    bool alignedLeft = Math.Abs(existing.X - line.X) <= Math.Max(avgH * 1.2, 20.0);
                    bool similarFont = Math.Abs(existing.LineHeight - line.LineHeight) <= avgH * 0.30;

                    if (verticalGap >= -avgH * 0.2 && verticalGap <= maxGap && horizOverlap && looksLikeParagraph && alignedLeft && similarFont)
                    {
                        match = existing;
                        break;
                    }
                }

                if (match != null)
                {
                    double newX = Math.Min(match.X, line.X);
                    double newY = Math.Min(match.Y, line.Y);
                    double newRight = Math.Max(match.X + match.Width, line.X + line.Width);
                    double newBottom = Math.Max(match.Y + match.Height, line.Y + line.Height);

                    match.Text = match.Text + " " + line.Text;
                    match.X = newX;
                    match.Y = newY;
                    match.Width = newRight - newX;
                    match.Height = newBottom - newY;
                    match.LineHeight = (match.LineHeight + line.LineHeight) * 0.5;
                    match.LineCount += 1;
                }
                else
                {
                    blocks.Add(new OcrBlock
                    {
                        Text = line.Text,
                        X = line.X,
                        Y = line.Y,
                        Width = line.Width,
                        Height = line.Height,
                        LineHeight = line.LineHeight,
                        LineCount = 1
                    });
                }
            }

            return blocks;
        }

        private static Task<T> AwaitWinRt<T>(IAsyncOperation<T> op)
        {
            TaskCompletionSource<T> tcs = new TaskCompletionSource<T>();
            op.Completed = delegate (IAsyncOperation<T> asyncInfo, AsyncStatus status)
            {
                if (status == AsyncStatus.Completed)
                    tcs.TrySetResult(asyncInfo.GetResults());
                else if (status == AsyncStatus.Canceled)
                    tcs.TrySetCanceled();
                else
                    tcs.TrySetException(asyncInfo.ErrorCode ?? new Exception("Operasi WinRT OCR gagal."));
            };
            return tcs.Task;
        }
    }
}
