using System.Numerics;
using MinaiAgent.Vision;

namespace MinaiAgent.Tracking;

/// <summary>
/// Static pose checks on a sanitised skeleton (frame pixels).
/// Tri-state checks return null when the joints they need are not visible, so a briefly
/// hidden wrist pauses a timer instead of breaking it.
/// </summary>
public static class Gestures
{
    /// <summary>Soldier pose: facing the camera, arms straight down along the body.</summary>
    public static bool? IsSoldier(Person p, float torso)
    {
        if (!p.Ok(Kp.LSho, Kp.RSho, Kp.LWri, Kp.RWri, Kp.LHip, Kp.RHip)) return null;
        float shoW = Math.Abs(p.P[Kp.RSho].X - p.P[Kp.LSho].X);
        if (shoW < 0.25f * torso) return false;                         // turned sideways

        foreach (var (sho, elb, wri, hip) in new[] { (Kp.LSho, Kp.LElb, Kp.LWri, Kp.LHip),
                                                      (Kp.RSho, Kp.RElb, Kp.RWri, Kp.RHip) })
        {
            if (p.P[wri].Y < p.P[hip].Y - 0.15f * torso) return false;  // wrist hangs at hip level
            if (Math.Abs(p.P[wri].X - p.P[sho].X) > 0.65f * shoW) return false;
            if (p.Ok(elb) && ElbowCos(p, sho, elb, wri) > -0.6f) return false;  // arm straight
        }
        return true;
    }

    /// <summary>
    /// Defocus pose: both hands raised above the head. Wrists and elbows are then far from the
    /// torso against the background, so even a low-resolution camera locates them reliably.
    /// If a wrist leaves the top of the frame, an elbow well above the shoulder still counts.
    /// No game gesture uses both arms up (two raised arms cancel the camera turn).
    /// </summary>
    public static bool? IsHandsUp(Person p, float torso)
    {
        if (!p.Ok(Kp.LSho, Kp.RSho)) return null;
        float shoY  = (p.P[Kp.LSho].Y + p.P[Kp.RSho].Y) / 2;
        float headY = p.Ok(Kp.Nose) ? p.P[Kp.Nose].Y : shoY - 0.45f * torso;

        foreach (var (elb, wri) in new[] { (Kp.LElb, Kp.LWri), (Kp.RElb, Kp.RWri) })
        {
            if (p.Ok(wri))
            {
                if (p.P[wri].Y > headY - 0.10f * torso) return false;          // hand above the head
                if (p.Ok(elb) && p.P[elb].Y > shoY) return false;              // elbow above the shoulder
            }
            else if (p.Ok(elb))
            {
                if (p.P[elb].Y > shoY - 0.35f * torso) return false;           // hand out of frame: elbow high
            }
            else return null;
        }
        return true;
    }

    public static bool IsTPose(Person p, int frameH)
    {
        if (!p.Ok(Kp.LSho, Kp.RSho, Kp.LElb, Kp.RElb, Kp.LWri, Kp.RWri)) return false;
        float t = 0.10f * frameH;
        bool Side(int sho, int elb, int wri) =>
            Math.Abs(p.P[wri].Y - p.P[sho].Y) < t && Math.Abs(p.P[elb].Y - p.P[sho].Y) < t;
        return Side(Kp.LSho, Kp.LElb, Kp.LWri) && Side(Kp.RSho, Kp.RElb, Kp.RWri);
    }

    /// <summary>
    /// Armpit angle hip→shoulder→wrist in frame-normalised coordinates (as the tuned
    /// thresholds expect): 0 = arm down, 90 = horizontal, 180 = straight up.
    /// </summary>
    public static float ArmAngle(Person p, int sho, int wri, int hip, int w, int h)
    {
        if (!p.Ok(sho, wri, hip)) return 0;
        Vector2 n = new(1f / w, 1f / h);
        var s = p.P[sho] * n;
        return AngleDeg((p.P[hip] * n) - s, (p.P[wri] * n) - s);
    }

    /// <summary>Cosine of the elbow angle in normalised coords: -1 = straight arm, 1 = fully bent.</summary>
    public static float ElbowCosNorm(Person p, int sho, int elb, int wri, int w, int h)
    {
        if (!p.Ok(sho, elb, wri)) return 0;
        Vector2 n = new(1f / w, 1f / h);
        var e = p.P[elb] * n;
        return Cos((p.P[sho] * n) - e, (p.P[wri] * n) - e);
    }

    static float ElbowCos(Person p, int sho, int elb, int wri) =>
        Cos(p.P[sho] - p.P[elb], p.P[wri] - p.P[elb]);

    static float Cos(Vector2 a, Vector2 b)
    {
        float la = a.Length(), lb = b.Length();
        if (la < 1e-6f || lb < 1e-6f) return 0;
        return Math.Clamp(Vector2.Dot(a, b) / (la * lb), -1, 1);
    }

    static float AngleDeg(Vector2 a, Vector2 b) => MathF.Acos(Cos(a, b)) * 180f / MathF.PI;
}

/// <summary>
/// Marching in place. Each leg's lift is measured against the other leg (no floor baseline to
/// drift): lift = max(other_ankle_y − ankle_y, other_knee_y − knee_y) / torso. A leg is up above
/// LiftOn, down below LiftOff; walking lasts while a leg is up and holdSec after it comes down,
/// so a slow, high knee raise never stops the movement.
/// </summary>
public sealed class MarchDetector
{
    const float LiftOn = 0.13f, LiftOff = 0.06f, Ema = 0.55f;

    readonly double _hold;
    public readonly float[] Lift = new float[2];
    readonly bool[] _up = new bool[2];
    double _lastDown = double.NegativeInfinity;
    public int Steps { get; private set; }

    public MarchDetector(double holdSec) => _hold = holdSec;

    public void Reset()
    {
        Lift[0] = Lift[1] = 0;
        _up[0] = _up[1] = false;
        _lastDown = double.NegativeInfinity;
        Steps = 0;
    }

    public bool Update(Person p, float torso, double now)
    {
        if (torso > 10)
        {
            (int kn, int an, int okn, int oan)[] legs =
            {
                (Kp.LKne, Kp.LAnk, Kp.RKne, Kp.RAnk),
                (Kp.RKne, Kp.RAnk, Kp.LKne, Kp.LAnk),
            };
            for (int i = 0; i < 2; i++)
            {
                var (kn, an, okn, oan) = legs[i];
                float? raw = null;
                if (p.Ok(an, oan)) raw = p.P[oan].Y - p.P[an].Y;
                if (p.Ok(kn, okn)) raw = Math.Max(raw ?? float.MinValue, p.P[okn].Y - p.P[kn].Y);
                if (raw is not float r) continue;

                Lift[i] = Lift[i] * (1 - Ema) + r / torso * Ema;
                if (!_up[i] && Lift[i] > LiftOn) { _up[i] = true; Steps++; }
                else if (_up[i] && Lift[i] < LiftOff) { _up[i] = false; _lastDown = now; }
            }
        }
        return _up[0] || _up[1] || now - _lastDown < _hold;
    }
}
