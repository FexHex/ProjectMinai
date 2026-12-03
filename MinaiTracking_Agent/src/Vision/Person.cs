using System.Numerics;

namespace MinaiAgent.Vision;

/// <summary>Axis-aligned box in frame pixels.</summary>
public readonly record struct Box(float X1, float Y1, float X2, float Y2)
{
    public float W  => X2 - X1;
    public float H  => Y2 - Y1;
    public float Cx => (X1 + X2) * 0.5f;
    public float Cy => (Y1 + Y2) * 0.5f;
    public Vector2 Center => new(Cx, Cy);
    public float Area => Math.Max(0, W) * Math.Max(0, H);

    public Box Shift(Vector2 d) => new(X1 + d.X, Y1 + d.Y, X2 + d.X, Y2 + d.Y);

    public Box Expand(float frac)
    {
        float dx = W * frac, dy = H * frac;
        return new(X1 - dx, Y1 - dy, X2 + dx, Y2 + dy);
    }

    public bool Contains(Vector2 p) => p.X >= X1 && p.X <= X2 && p.Y >= Y1 && p.Y <= Y2;

    public static float IoU(Box a, Box b)
    {
        float ix = Math.Min(a.X2, b.X2) - Math.Max(a.X1, b.X1);
        float iy = Math.Min(a.Y2, b.Y2) - Math.Max(a.Y1, b.Y1);
        if (ix <= 0 || iy <= 0) return 0;
        float inter = ix * iy;
        return inter / (a.Area + b.Area - inter + 1e-6f);
    }
}

/// <summary>COCO-17 keypoint indices.</summary>
public static class Kp
{
    public const int Nose = 0;
    public const int LSho = 5,  RSho = 6;
    public const int LElb = 7,  RElb = 8;
    public const int LWri = 9,  RWri = 10;
    public const int LHip = 11, RHip = 12;
    public const int LKne = 13, RKne = 14;
    public const int LAnk = 15, RAnk = 16;
    public const int Count = 17;
    public const float MinConf = 0.30f;

    public static readonly (int A, int B)[] Skeleton =
    {
        (5, 6), (5, 7), (7, 9), (6, 8), (8, 10),
        (5, 11), (6, 12), (11, 12),
        (11, 13), (13, 15), (12, 14), (14, 16),
    };
}

/// <summary>One detected person: box, 17 keypoints and (lazily) an appearance histogram.</summary>
public sealed class Person
{
    public Box Box;
    public float Score;
    public readonly Vector2[] P = new Vector2[Kp.Count];
    public readonly float[]   C = new float[Kp.Count];
    public float[]? Hist;     // appearance, filled by Appearance.Ensure

    public bool Ok(int k) => C[k] >= Kp.MinConf;
    public bool Ok(params int[] ks) { foreach (int k in ks) if (C[k] < Kp.MinConf) return false; return true; }

    public Person Clone()
    {
        var p = new Person { Box = Box, Score = Score, Hist = Hist };
        Array.Copy(P, p.P, Kp.Count);
        Array.Copy(C, p.C, Kp.Count);
        return p;
    }
}
