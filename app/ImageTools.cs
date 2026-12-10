// PCleaner - Bild-Werkzeuge (aehnliche Bilder + Vorschaubilder).
// Wird getrennt geladen: Wenn das hier nicht klappt, laeuft der Rest der App trotzdem.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace PCleaner
{
    public static class ImageTools
    {
        static Image Open(string path, out Stream stream)
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try { return Image.FromStream(stream, false, false); }
            catch { stream.Dispose(); stream = null; throw; }
        }

        static bool HasExifThumb(Image img)
        {
            try { foreach (int id in img.PropertyIdList) if (id == 0x501B) return true; } catch { }
            return false;
        }

        static void FixOrientation(Image img)
        {
            try
            {
                foreach (PropertyItem p in img.PropertyItems)
                {
                    if (p.Id != 0x0112 || p.Value == null || p.Value.Length < 1) continue;
                    int o = p.Value[0];
                    if (o == 3) img.RotateFlip(RotateFlipType.Rotate180FlipNone);
                    else if (o == 6) img.RotateFlip(RotateFlipType.Rotate90FlipNone);
                    else if (o == 8) img.RotateFlip(RotateFlipType.Rotate270FlipNone);
                }
            }
            catch { }
        }

        // "Fingerabdruck" eines Bildes: aehnliche Bilder haben fast gleiche Zahlen
        public static long DHash(string path)
        {
            Stream st;
            using (Image img = Open(path, out st))
            using (st)
            using (var bmp = new Bitmap(9, 8, PixelFormat.Format24bppRgb))
            {
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    if (HasExifThumb(img) && img.Width * img.Height > 4000000)
                    {
                        using (Image th = img.GetThumbnailImage(64, 64, null, IntPtr.Zero)) g.DrawImage(th, 0, 0, 9, 8);
                    }
                    else g.DrawImage(img, 0, 0, 9, 8);
                }
                long h = 0;
                int bit = 0;
                bool allSame = true;
                int first = -1;
                for (int y = 0; y < 8; y++)
                {
                    for (int x = 0; x < 8; x++)
                    {
                        Color a = bmp.GetPixel(x, y), b = bmp.GetPixel(x + 1, y);
                        int ga = a.R * 30 + a.G * 59 + a.B * 11, gb = b.R * 30 + b.G * 59 + b.B * 11;
                        if (first < 0) first = ga; else if (Math.Abs(ga - first) > 300) allSame = false;
                        if (ga > gb) h |= 1L << bit;
                        bit++;
                    }
                }
                if (allSame) return 0;
                if (h == 0) h = 1;
                return h;
            }
        }

        static ImageCodecInfo Jpeg()
        {
            foreach (ImageCodecInfo c in ImageCodecInfo.GetImageEncoders()) if (c.MimeType == "image/jpeg") return c;
            return null;
        }

        // Kleines Vorschaubild als JPEG
        public static byte[] Thumb(string path, int size)
        {
            Stream st;
            using (Image img = Open(path, out st))
            using (st)
            {
                double f = Math.Min((double)size / img.Width, (double)size / img.Height);
                if (f > 1) f = 1;
                int w = Math.Max(1, (int)(img.Width * f)), h = Math.Max(1, (int)(img.Height * f));
                using (var bmp = new Bitmap(w, h, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.Clear(Color.FromArgb(26, 32, 48));
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        if (HasExifThumb(img) && img.Width * img.Height > 4000000)
                        {
                            using (Image th = img.GetThumbnailImage(w, h, null, IntPtr.Zero)) g.DrawImage(th, 0, 0, w, h);
                        }
                        else g.DrawImage(img, 0, 0, w, h);
                    }
                    // Ausrichtung des Originals auf das Vorschaubild uebertragen
                    try
                    {
                        foreach (PropertyItem p in img.PropertyItems)
                        {
                            if (p.Id != 0x0112 || p.Value == null || p.Value.Length < 1) continue;
                            int o = p.Value[0];
                            if (o == 3) bmp.RotateFlip(RotateFlipType.Rotate180FlipNone);
                            else if (o == 6) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);
                            else if (o == 8) bmp.RotateFlip(RotateFlipType.Rotate270FlipNone);
                        }
                    }
                    catch { }
                    using (var ms = new MemoryStream())
                    {
                        ImageCodecInfo enc = Jpeg();
                        if (enc != null)
                        {
                            var ep = new EncoderParameters(1);
                            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 80L);
                            bmp.Save(ms, enc, ep);
                        }
                        else bmp.Save(ms, ImageFormat.Jpeg);
                        return ms.ToArray();
                    }
                }
            }
        }
    }
}
