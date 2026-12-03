using System.Numerics;
using MinaiAgent.Vision;
using OpenCvSharp;

namespace MinaiAgent.Tracking;

/// <summary>
/// Follows ONE specific person across frames and never hands over to someone else.
///
/// Geometry is anchored on the torso centre and scaled by torso length, so raising arms or a
/// T-pose (which reshape the box) do not look like movement. Each frame every detection is
/// scored by distance from the predicted torso position, box overlap and clothing colours;
/// people whose own speed differs from the player's (a passer-by walking across while the
/// player marches in place) and people in clearly different clothes are rejected outright.
/// A frame where two detections are equally plausible is skipped instead of guessed.
/// After the person has been missing (hidden behind someone), a detection is accepted again
/// only if it looks like them, is near where they vanished and stays put for several frames.
///
/// Keypoints are sanitised: points outside the person's box, points that teleport, bones that
/// become impossibly long and points that coincide with an overlapping person's keypoints are
/// dropped for that frame, so crossing skeletons do not leak into gestures.
/// </summary>
public sealed class TargetTrack
{
    const int   ReacquireFrames = 3;      // after any loss: consecutive matches needed…
    const float ReacquireMinSec = 0.15f;  // …spanning at least this long…
    const float ReacquireStill  = 0.2f;   // …staying within this many torso lengths of the first one
    const float AmbiguityMargin = 0.08f;
    const float SizeTol         = 0.35f;  // torso length change allowed vs. the track
    const float LostSpeedMax    = 0.8f;   // while lost: candidate's own speed, torso lengths / s
    const float MaxJumpSpeed    = 4.0f;   // while tracked: speed change in one frame, torso lengths / s
    const float JumpLimit       = 0.9f;   // keypoint move per frame, in torso lengths
    const int   JumpConfirm     = 3;      // frames a big jump must persist to be believed

    static readonly (int A, int B, float Max)[] Bones =
    {
        (Kp.LSho, Kp.LElb, 0.95f), (Kp.LElb, Kp.LWri, 0.85f),
        (Kp.RSho, Kp.RElb, 0.95f), (Kp.RElb, Kp.RWri, 0.85f),
        (Kp.LHip, Kp.LKne, 1.30f), (Kp.LKne, Kp.LAnk, 1.30f),
        (Kp.RHip, Kp.RKne, 1.30f), (Kp.RKne, Kp.RAnk, 1.30f),
    };

    public Box Box { get; private set; }
    public Person Current { get; private set; }   // sanitised keypoints of the last accepted frame
    public bool Contested { get; private set; }   // someone overlaps the person right now
    public bool ExitLike { get; private set; }    // vanished at / towards the frame edge
    public float Torso => _torso;

    Vector2 _anchor, _vel;                  // torso centre and its velocity (px/s)
    float _scale, _torso, _selfSim = 0.85f; // body scale = smoothed torso length
    float[]? _model;
    double _lastSeen;
    double? _lostSince;
    int _streak;
    Vector2 _streakAnchor;
    double _streakStart;
    readonly int[] _jump = new int[Kp.Count];

    public TargetTrack(Person p, double now)
    {
        Box = p.Box;
        _anchor = Anchor(p);
        _scale = _torso = Scale(p);
        _model = p.Hist?.ToArray();
        _lastSeen = now;
        Current = p.Clone();
    }

    public bool IsLost => _lostSince != null;
    public double LostFor(double now) => _lostSince is double s ? now - s : 0;

    /// <summary>Torso centre — unlike the box it does not move when arms are raised.</summary>
    public static Vector2 Anchor(Person p) =>
        p.Ok(Kp.LSho, Kp.RSho, Kp.LHip, Kp.RHip)
            ? (p.P[Kp.LSho] + p.P[Kp.RSho] + p.P[Kp.LHip] + p.P[Kp.RHip]) / 4
            : new(p.Box.Cx, p.Box.Y1 + 0.35f * p.Box.H);

    public static float Scale(Person p) => TorsoLen(p) ?? p.Box.H * 0.32f;

    /// <summary>Returns the detection that is this person in the current frame, or null.</summary>
    /// <param name="motion">already updated with this frame's detections</param>
    public Person? Step(IReadOnlyList<Person> dets, Motion motion, Mat? hsv, int fw, int fh, double now)
        => Match(dets, motion, hsv, fw, fh, now);

    Person? Match(IReadOnlyList<Person> dets, Motion motion, Mat? hsv, int fw, int fh, double now)
    {
        double lostFor = LostFor(now);
        bool lost = _lostSince != null;
        float dt = (float)Math.Min(now - _lastSeen, 0.5);
        var predA = _anchor + _vel * dt;
        var predBox = Box.Shift(_vel * dt);
        float gate = lost ? 0.9f + 1.5f * (float)Math.Min(lostFor, 1.0) : 0.9f;   // anchor move, torso lengths
        bool seenLastFrame = !lost && Math.Abs(_lastSeen - motion.PrevFrameT) < 1e-6;

        Person? best = null, second = null;
        float bestScore = -1, secondScore = -1, bestIoU = 0, secondIoU = 0, bestSim = -1;

        foreach (var d in dets)
        {
            float sc = Scale(d);
            float r = sc / Math.Max(_scale, 1);
            if (r > 1 + SizeTol || r < 1 / (1 + SizeTol)) continue;
            var a = Anchor(d);
            float cd = Vector2.Distance(a, predA) / Math.Max(_scale, 1);
            if (cd > gate) continue;

            if (seenLastFrame)
            {
                // must come from where the player was a frame ago — not from someone else's spot,
                // and not out of nowhere
                if (motion.From(d) is not Vector2 from || Vector2.Distance(from, _anchor) > 0.25f * _scale) continue;
                // the player cannot teleport, and if someone right next to them just vanished the two
                // may have merged into this one detection — then it is not safe to say who it is
                if (motion.Velocity(d) is Vector2 v0 && Vector2.Distance(v0, _vel) > MaxJumpSpeed * _scale) continue;
                if (motion.SomeoneVanishedNear(_anchor, 1.0f * _scale)) continue;
            }
            else if (lost)
            {
                // while hidden the player stands; someone walking past (or of unknown motion) is not them
                if (motion.Velocity(d) is not Vector2 v || v.Length() > LostSpeedMax * _scale) continue;
            }

            Appearance.Ensure(d, hsv);
            bool known = d.Hist != null && _model != null;
            float sim = known ? Appearance.Similarity(d.Hist, _model) : -1;
            float rel = known ? sim - _selfSim : 0;
            float iou = Box.IoU(predBox, d.Box);

            if (lost && (!known || rel < -0.12f)) continue;              // must clearly look like them
            if (known && rel < -0.30f) continue;                          // clearly someone else

            float app = known ? Math.Clamp(1 + rel * 2.5f, 0, 1) : 0.5f;
            float score = 0.25f * iou + 0.45f * Math.Max(0, 1 - cd / gate) + 0.30f * app;

            if (score > bestScore)
            {
                second = best; secondScore = bestScore; secondIoU = bestIoU;
                best = d; bestScore = score; bestIoU = iou; bestSim = sim;
            }
            else if (score > secondScore)
            {
                second = d; secondScore = score; secondIoU = iou;
            }
        }

        if (best == null || bestScore < 0.30f) return Miss(fw, fh, now);

        bool ambiguous = second != null && bestScore - secondScore < AmbiguityMargin
                         && !(bestIoU > 0.6f && secondIoU < 0.3f);
        if (ambiguous) return Miss(fw, fh, now);

        if (lost)
        {
            var a = Anchor(best);
            if (_streak > 0 && Vector2.Distance(a, _streakAnchor) < ReacquireStill * _scale) _streak++;
            else { _streak = 1; _streakAnchor = a; _streakStart = now; }
            if (_streak < ReacquireFrames || now - _streakStart < ReacquireMinSec)
                return Miss(fw, fh, now, keepStreak: true);
            _vel = Vector2.Zero;
        }
        _streak = 0;

        Accept(best, bestSim, dets, now);
        return best;
    }

    Person? Miss(int fw, int fh, double now, bool keepStreak = false)
    {
        if (!keepStreak) _streak = 0;
        if (_lostSince == null)
        {
            _lostSince = now;
            float m = 0.04f * fw;
            bool atEdge = Box.X1 <= m || Box.X2 >= fw - m;
            bool nearEdge = Box.X1 <= 0.15f * fw || Box.X2 >= 0.85f * fw;
            bool outward = Box.Cx < fw * 0.5f ? _vel.X < -0.3f * _scale : _vel.X > 0.3f * _scale;
            bool tooClose = Box.H >= 0.95f * fh;
            ExitLike = atEdge || (nearEdge && outward) || tooClose;
        }
        Contested = false;
        return null;
    }

    void Accept(Person d, float sim, IReadOnlyList<Person> dets, double now)
    {
        var a = Anchor(d);
        float dtSeen = (float)(now - _lastSeen);
        if (_lostSince == null && dtSeen > 1e-3f && dtSeen < 0.5f)
            _vel = _vel * 0.6f + (a - _anchor) / dtSeen * 0.4f;

        Contested = false;
        foreach (var o in dets)
            if (!ReferenceEquals(o, d) && Box.IoU(o.Box, d.Box) > 0.10f) { Contested = true; break; }

        Current = Sanitise(d, a - _anchor, dets, now);
        Box = d.Box;
        _anchor = a;
        _scale = _scale * 0.8f + Scale(d) * 0.2f;
        _lastSeen = now;
        _lostSince = null;
        ExitLike = false;

        // learn the look only from clean, unambiguous frames
        if (d.Hist != null && !Contested)
        {
            if (_model == null) _model = d.Hist.ToArray();
            else if (sim >= _selfSim - 0.2f)
            {
                Appearance.Blend(_model, d.Hist, 0.05f);
                _selfSim = Math.Clamp(_selfSim * 0.95f + sim * 0.05f, 0.5f, 0.98f);
            }
        }
        if (TorsoLen(Current) is float t && !Contested) _torso = _torso * 0.9f + t * 0.1f;
    }

    Person Sanitise(Person d, Vector2 shift, IReadOnlyList<Person> dets, double now)
    {
        var s = d.Clone();
        var area = d.Box.Expand(0.15f);
        bool havePrev = now - _lastSeen < 0.4 && _lostSince == null;

        for (int k = 0; k < Kp.Count; k++)
        {
            if (!s.Ok(k)) { _jump[k] = 0; continue; }
            if (!area.Contains(s.P[k])) { s.C[k] = 0; continue; }

            if (havePrev && Current.Ok(k))
            {
                float jump = Vector2.Distance(s.P[k], Current.P[k] + shift) / Math.Max(_torso, 1);
                if (jump > JumpLimit && ++_jump[k] < JumpConfirm) { s.C[k] = 0; continue; }
            }
            _jump[k] = 0;
        }

        foreach (var (a, b, max) in Bones)
            if (s.Ok(a) && s.Ok(b) && Vector2.Distance(s.P[a], s.P[b]) > max * _torso)
                s.C[b] = 0;

        // a joint sitting on top of an overlapping person's same joint cannot be attributed
        foreach (var o in dets)
        {
            if (ReferenceEquals(o, d) || Box.IoU(o.Box, d.Box) <= 0.05f) continue;
            for (int k = 0; k < Kp.Count; k++)
                if (s.Ok(k) && o.Ok(k) && Vector2.Distance(s.P[k], o.P[k]) < 0.05f * d.Box.H)
                    s.C[k] = 0;
        }
        return s;
    }

    public static float? TorsoLen(Person p)
    {
        if (!p.Ok(Kp.LSho, Kp.RSho, Kp.LHip, Kp.RHip)) return null;
        var sho = (p.P[Kp.LSho] + p.P[Kp.RSho]) / 2;
        var hip = (p.P[Kp.LHip] + p.P[Kp.RHip]) / 2;
        float t = Vector2.Distance(sho, hip);
        return t > 10 ? t : null;
    }
}
