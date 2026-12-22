namespace CameraTelephone;

/// <summary>
/// Redresse, retourne et redimensionne une image BGR en un seul passage, sur tous les cœurs.
/// GDI+ mettait 46 ms par image 1080p tournée, trop pour 30 images/s.
/// </summary>
public static class FrameFitter
{
    /// <summary>Pour chaque position de la cible : les deux pixels source voisins et le poids (sur 256) du second.</summary>
    private readonly record struct Axis(int[] First, int[] Second, int[] Weight);

    /// <param name="quarterTurns">Quarts de tour horaires à appliquer à la source.</param>
    /// <param name="fill">Vrai : remplit le cadre en rognant. Faux : image entière, bords noirs.</param>
    public static unsafe void Fit(IntPtr source, int sourceWidth, int sourceHeight, int stride,
        byte[] target, int width, int height, int quarterTurns, bool mirror, bool fill)
    {
        var turned = (quarterTurns & 1) == 1;
        double seenWidth = turned ? sourceHeight : sourceWidth, seenHeight = turned ? sourceWidth : sourceHeight;
        double sx = width / seenWidth, sy = height / seenHeight;
        var scale = fill ? Math.Max(sx, sy) : Math.Min(sx, sy);
        int w = (int)Math.Round(seenWidth * scale), h = (int)Math.Round(seenHeight * scale);
        int left = (width - w) / 2, top = (height - h) / 2;
        int x0 = Math.Max(0, left), x1 = Math.Min(width, left + w);
        int y0 = Math.Max(0, top), y1 = Math.Min(height, top + h);

        // Une rotation d'un quart de tour échange les axes ; chaque axe de la source ne dépend
        // donc que d'un seul axe de la cible.
        var reverseX = quarterTurns is 1 or 2 != mirror;
        var reverseY = quarterTurns is 2 or 3;
        var across = MakeAxis(x0, x1, left, w, turned ? sourceHeight : sourceWidth, turned ? stride : 3, reverseX);
        var down = MakeAxis(y0, y1, top, h, turned ? sourceWidth : sourceHeight, turned ? 3 : stride, reverseY);

        if (x0 > 0 || y0 > 0 || x1 < width || y1 < height) Array.Clear(target);
        Parallel.For(y0, y1, y =>
        {
            var from = (byte*)source;
            byte* rowA = from + down.First[y - y0], rowB = from + down.Second[y - y0];
            var weightY = down.Weight[y - y0];
            fixed (byte* start = &target[(y * width + x0) * 3])
            {
                var to = start;
                for (var i = 0; i < across.First.Length; i++, to += 3)
                {
                    int a = across.First[i], b = across.Second[i], weightX = across.Weight[i];
                    if ((weightX | weightY) == 0)
                    {
                        to[0] = rowA[a]; to[1] = rowA[a + 1]; to[2] = rowA[a + 2];
                        continue;
                    }
                    for (var c = 0; c < 3; c++)
                    {
                        var high = rowA[a + c] * (256 - weightX) + rowA[b + c] * weightX;
                        var low = rowB[a + c] * (256 - weightX) + rowB[b + c] * weightX;
                        to[c] = (byte)((high * (256 - weightY) + low * weightY + 32768) >> 16);
                    }
                }
            }
        });
    }

    private static Axis MakeAxis(int from, int to, int origin, int length, int sourceLength, int step, bool reverse)
    {
        var axis = new Axis(new int[to - from], new int[to - from], new int[to - from]);
        for (var i = from; i < to; i++)
        {
            var place = (i - origin + 0.5) / length;
            if (reverse) place = 1 - place;
            var exact = Math.Clamp(place * sourceLength - 0.5, 0, sourceLength - 1);
            var whole = (int)exact;
            var weight = (int)Math.Round((exact - whole) * 256);
            if (weight == 256) { whole++; weight = 0; }
            axis.First[i - from] = whole * step;
            axis.Second[i - from] = Math.Min(whole + 1, sourceLength - 1) * step;
            axis.Weight[i - from] = weight;
        }
        return axis;
    }
}
