using System.Drawing.Imaging;
using System.Runtime.InteropServices;

sealed partial class Realtime
{
    // Only recompute the band on a size, DPI or fill change. Average 8x8 subpixels
    // at the curves; premultiplied coverage is independent of the desktop colour.
    sealed class PerPixelEdge : IDisposable
    {
        Bitmap? cache;
        (Size Size, float Radius, Color Fill, int Dpi) key;
        public void Dispose() { cache?.Dispose(); cache = null; }

        public void Draw(Graphics graphics, Size size, float radius, Color fill, int dpi)
        {
            var wanted = (size, radius, fill, dpi);
            if (cache == null || key != wanted)
            {
                var next = Rasterize(size, radius, fill, dpi);
                cache?.Dispose();
                cache = next;
                key = wanted;
            }
            graphics.DrawImageUnscaled(cache, Point.Empty);
        }

        internal static Bitmap Rasterize(Size size, float radius, Color color, int dpi)
        {
            int w = size.Width, h = size.Height;
            float r = Math.Min(radius, Math.Min(w, h) * .5f);
            float line = Math.Clamp(dpi / 128f, .65f, 1.6f);
            int band = (int)Math.Ceiling(Math.Max(3.5, line + 2.25));
            var pixels = new int[w * h];
            int halfWidth = (w + 1) / 2, halfHeight = (h + 1) / 2;
            for (int y = 0; y < halfHeight; y++)
            {
                int extent = y < band ? halfWidth : Math.Min(halfWidth, (int)Math.Ceiling(r) + band);
                for (int x = 0; x < extent; x++)
                {
                    int coverage = 0, border = 0;
                    if (x >= r || y >= r)
                    {
                        int d = Math.Min(x, y);
                        if (d >= band) continue;
                        coverage = 64;
                        border = (int)Math.Round(64 * Math.Clamp(line - d, 0, 1));
                    }
                    else
                    {
                        float a = r - x, b = r - y;
                        float distance = r - MathF.Sqrt(a*a + b*b);
                        if (distance < -1.5f || distance > band) continue;
                        if (distance > line) coverage = 64;
                        else for (int j = 0; j < 8; j++)
                        {
                            float dy = Math.Max(0, b - (j + .5f) / 8);
                            for (int i = 0; i < 8; i++)
                            {
                                float dx = Math.Max(0, a - (i + .5f) / 8);
                                float d2 = dx*dx + dy*dy;
                                if (d2 > r*r) continue;
                                coverage++;
                                if (d2 > (r-line)*(r-line)) border++;
                            }
                        }
                    }
                    if (coverage == 0) continue;
                    int Channel(int value, int edge) => (value * (coverage-border) + edge * border + 32) / 64;
                    int argb = ((255*coverage + 32)/64 << 24) | (Channel(color.R, Edge.R) << 16) |
                        (Channel(color.G, Edge.G) << 8) | Channel(color.B, Edge.B);
                    int u = y*w, v = (h-1-y)*w;
                    pixels[u+x] = pixels[u+w-1-x] = pixels[v+x] = pixels[v+w-1-x] = argb;
                }
            }
            var result = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            var data = result.LockBits(new Rectangle(Point.Empty, size), ImageLockMode.WriteOnly, result.PixelFormat);
            try { Marshal.Copy(pixels, 0, data.Scan0, pixels.Length); }
            finally { result.UnlockBits(data); }
            return result;
        }
    }
}
