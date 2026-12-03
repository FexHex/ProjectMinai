using OpenCvSharp;

namespace MinaiAgent.Vision;

/// <summary>
/// Clothing colour signature: HSV histograms of the torso (shoulders→hips) and the thighs
/// (hips→knees), cut out with keypoint polygons so the background and neighbours mostly stay out.
/// Two people are told apart by Bhattacharyya similarity of these signatures.
/// </summary>
public static class Appearance
{
    const int HBins = 18, SBins = 8, Part = HBins * SBins;
    public const int Length = 2 * Part;

    /// <summary>Fills p.Hist from the HSV frame if it is not set yet.</summary>
    public static void Ensure(Person p, Mat? hsv)
    {
        if (p.Hist != null || hsv == null) return;
        var h = new float[Length];
        bool torso = Region(hsv, p, TorsoPoly(p), BoxPart(p.Box, 0.18f, 0.50f), h, 0);
        bool legs  = Region(hsv, p, LegsPoly(p),  BoxPart(p.Box, 0.50f, 0.75f), h, Part);
        if (!torso && !legs) return;
        if (torso != legs)                                  // one part only — renormalise to sum 1
            for (int i = 0; i < Length; i++) h[i] *= 2;
        p.Hist = h;
    }

    /// <summary>1 = identical colours, 0 = nothing in common.</summary>
    public static float Similarity(float[]? a, float[]? b)
    {
        if (a == null || b == null) return 0.5f;          // unknown — neutral
        double bc = 0;
        for (int i = 0; i < Length; i++) bc += Math.Sqrt(a[i] * b[i]);
        return (float)Math.Clamp(bc, 0, 1);               // Bhattacharyya coefficient (both sum to 1)
    }

    public static void Blend(float[] model, float[] obs, float rate)
    {
        for (int i = 0; i < Length; i++) model[i] = model[i] * (1 - rate) + obs[i] * rate;
    }

    static Point[]? TorsoPoly(Person p)
    {
        if (!p.Ok(Kp.LSho, Kp.RSho, Kp.LHip, Kp.RHip)) return null;
        return Shrink(new[] { p.P[Kp.LSho], p.P[Kp.RSho], p.P[Kp.RHip], p.P[Kp.LHip] }, 0.15f);
    }

    static Point[]? LegsPoly(Person p)
    {
        if (!p.Ok(Kp.LHip, Kp.RHip, Kp.LKne, Kp.RKne)) return null;
        return Shrink(new[] { p.P[Kp.LHip], p.P[Kp.RHip], p.P[Kp.RKne], p.P[Kp.LKne] }, 0.15f);
    }

    static Point[] Shrink(System.Numerics.Vector2[] q, float f)
    {
        var c = (q[0] + q[1] + q[2] + q[3]) / 4;
        return q.Select(v => { var s = c + (v - c) * (1 - f); return new Point((int)s.X, (int)s.Y); }).ToArray();
    }

    static Rect BoxPart(Box b, float from, float to)
    {
        float x1 = b.X1 + b.W * 0.25f, x2 = b.X2 - b.W * 0.25f;
        return new Rect((int)x1, (int)(b.Y1 + b.H * from), Math.Max(1, (int)(x2 - x1)), Math.Max(1, (int)(b.H * (to - from))));
    }

    static bool Region(Mat hsv, Person p, Point[]? poly, Rect fallback, float[] dst, int offset)
    {
        Rect roi = poly != null ? Cv2.BoundingRect(poly) : fallback;
        roi = roi.Intersect(new Rect(0, 0, hsv.Width, hsv.Height));
        if (roi.Width < 4 || roi.Height < 4) return false;

        using var sub  = new Mat(hsv, roi);
        using var mask = new Mat(roi.Height, roi.Width, MatType.CV_8UC1, Scalar.All(poly == null ? 255 : 0));
        if (poly != null)
            Cv2.FillConvexPoly(mask, poly.Select(q => new Point(q.X - roi.X, q.Y - roi.Y)).ToArray(), Scalar.All(255));

        using var hist = new Mat();
        Cv2.CalcHist(new[] { sub }, new[] { 0, 1 }, mask, hist, 2, new[] { HBins, SBins },
                     new[] { new Rangef(0, 180), new Rangef(0, 256) });
        double sum = Cv2.Sum(hist).Val0;
        if (sum < 10) return false;
        for (int i = 0; i < HBins; i++)
            for (int j = 0; j < SBins; j++)
                dst[offset + i * SBins + j] = (float)(hist.At<float>(i, j) / sum * 0.5);
        return true;
    }
}
