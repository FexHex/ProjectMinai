using MinaiAgent.Vision;
using OpenCvSharp;

namespace MinaiAgent.Tracking;

public enum Phase { Idle, Locked }

[Flags]
public enum Gesture
{
    None        = 0,
    Soldier     = 1 << 0,
    LeftRaised  = 1 << 1,
    RightRaised = 1 << 2,
    TPose       = 1 << 3,
    WalkFwd     = 1 << 4,
    WalkBack    = 1 << 5,
    HandsFold   = 1 << 6,
    HandsUp     = 1 << 7,
}

public sealed class BodyState
{
    public Phase   Phase;
    public bool    Focused;            // locked AND the player is visible this frame
    public Gesture Gestures;
    public float   LeftRaise, RightRaise;
    public float   CamLeftSpeed, CamRightSpeed;
    public float   LockProgress;       // Idle: soldier-pose hold 0…1
    public float   DefocusProgress;    // Locked: hands-up hold 0…1
    public bool Has(Gesture g) => (Gestures & g) != 0;
}

/// <summary>
/// Exactly one person at a time, from focusing to playing:
///
///   Idle — the first person holding the soldier pose becomes the candidate and is followed by
///          a TargetTrack; everyone else is ignored. Only a clearly closer person who also holds
///          the soldier pose may replace the candidate, and only before focus is taken.
///          Holding the pose for lock_hold_sec locks onto the candidate.
///   Locked — only that person drives the game, for the whole session. Nobody else can ever take
///          over. Focus ends when they hold both hands up for defocus_hold_sec, leave the frame
///          (lost at / towards an edge for lost_grace_sec) or stay hidden behind someone for
///          longer than occlusion_sec.
/// </summary>
public sealed class FocusManager
{
    const float CamAngleMin = 15f, CamAngleAct = 30f, CamAngleMax = 150f;
    const float FoldThresh = 0.20f;
    const float CandidateLostSec = 0.5f;    // candidate gone this long → reset focusing
    const float PoseBreakSec = 0.4f;        // soldier pose broken this long → reset timer
    const float PoseUnknownSec = 1.0f;      // pose not verifiable (occluded joints) → timer pauses
    const float ChallengerRatio = 1.3f;     // a closer soldier must be this much taller…
    const float ChallengerSec = 0.6f;       // …for this long to replace the candidate

    readonly AgentConfig _cfg;
    readonly MarchDetector _march;
    readonly Motion _motion = new();
    const float StillSpeed = 0.6f;          // torso lengths / s — focusing needs a person standing still

    public Phase Phase { get; private set; } = Phase.Idle;
    public TargetTrack? Target { get; private set; }      // candidate (Idle) or player (Locked)
    public IReadOnlyList<Person> Others => _others;
    public BodyState State { get; private set; } = new();
    public float LeftFold { get; private set; }
    public float RightFold { get; private set; }
    public MarchDetector March => _march;

    List<Person> _others = new();
    double _holdStart, _holdAccum;             // soldier-pose hold timer (pauses while unknown)
    double? _poseBrokenSince, _poseUnknownSince;
    double? _defocusSince;
    Box _challengerBox; double? _challengerSince;
    double _cooldownUntil;                     // no new focusing right after a defocus
    const float DefocusCooldownSec = 1.5f;

    public FocusManager(AgentConfig cfg)
    {
        _cfg = cfg;
        _march = new MarchDetector(cfg.WalkHoldSec);
    }

    public BodyState Update(IReadOnlyList<Person> dets, Mat? hsv, int w, int h, double now)
    {
        _motion.Update(dets, now);
        State = Phase == Phase.Idle ? Idle(dets, hsv, w, h, now) : Locked(dets, hsv, w, h, now);
        return State;
    }

    // ── Idle: choose and verify one candidate ────────────────────────────────

    BodyState Idle(IReadOnlyList<Person> dets, Mat? hsv, int w, int h, double now)
    {
        Person? me = null;
        if (Target != null)
        {
            me = Target.Step(dets, _motion, hsv, w, h, now);
            if (me == null && Target.LostFor(now) >= CandidateLostSec) ResetCandidate("candidate lost");
        }
        _others = dets.Where(d => !ReferenceEquals(d, me)).ToList();

        if (Target == null && now >= _cooldownUntil)
        {
            // first soldier wins; the tallest (closest) one if several start in the same frame
            Person? pick = null;
            foreach (var d in dets)
                if (IsStillSoldier(d) && (pick == null || d.Box.H > pick.Box.H)) pick = d;
            if (pick != null)
            {
                Appearance.Ensure(pick, hsv);
                Target = new TargetTrack(pick, now);
                _holdAccum = 0; _holdStart = now;
                _poseBrokenSince = _poseUnknownSince = null;
                Log.Write("[FOCUS] candidate selected");
                me = pick;
                _others = dets.Where(d => !ReferenceEquals(d, pick)).ToList();
            }
        }
        else if (me != null)
        {
            CheckChallenger(hsv, now);
        }

        bool soldier = false;
        if (Target != null && me != null)
        {
            bool? pose = Gestures.IsSoldier(Target.Current, Target.Torso);
            if (pose == true && _motion.Speed(me) > StillSpeed) pose = false;      // walking past
            if (pose == true)
            {
                if (_poseUnknownSince != null || _poseBrokenSince != null) _holdStart = now;
                _poseBrokenSince = _poseUnknownSince = null;
                soldier = true;
            }
            else if (pose == null)
            {
                Pause(now);
                _poseUnknownSince ??= now;
                if (now - _poseUnknownSince > PoseUnknownSec) ResetCandidate("pose not visible");
            }
            else
            {
                Pause(now);
                _poseBrokenSince ??= now;
                if (now - _poseBrokenSince > PoseBreakSec) ResetCandidate("pose broken");
            }
        }
        else if (Target != null)                   // candidate momentarily hidden: timer pauses
        {
            Pause(now);
            _poseUnknownSince ??= now;
        }

        double held = Target == null ? 0 : _holdAccum + (soldier ? now - _holdStart : 0);
        if (Target != null && soldier && held >= _cfg.LockHoldSec)
        {
            Phase = Phase.Locked;
            _defocusSince = null;
            _march.Reset();
            Log.Write(">>> FOCUSED <<<");
        }

        return new BodyState
        {
            Phase = Phase,
            Gestures = soldier ? Gesture.Soldier : Gesture.None,
            LockProgress = Target == null ? 0 : (float)Math.Clamp(held / _cfg.LockHoldSec, 0, 1),
        };
    }

    /// <summary>Soldier pose while standing still (someone walking by with arms down does not count).</summary>
    bool IsStillSoldier(Person d) =>
        _motion.Speed(d) is float s && s < StillSpeed
        && Gestures.IsSoldier(d, TargetTrack.TorsoLen(d) ?? d.Box.H * 0.3f) == true;

    void Pause(double now)
    {
        if (_poseBrokenSince == null && _poseUnknownSince == null) _holdAccum += now - _holdStart;
        _holdStart = now;
    }

    /// <summary>A clearly closer person also standing as a soldier may take over the focusing step.</summary>
    void CheckChallenger(Mat? hsv, double now)
    {
        Person? best = null;
        foreach (var d in _others)
            if (d.Box.H > Target!.Box.H * ChallengerRatio && IsStillSoldier(d)
                && (best == null || d.Box.H > best.Box.H)) best = d;

        if (best == null) { _challengerSince = null; return; }
        if (_challengerSince == null || Box.IoU(_challengerBox, best.Box) < 0.3f) _challengerSince = now;
        _challengerBox = best.Box;
        if (now - _challengerSince >= ChallengerSec)
        {
            Appearance.Ensure(best, hsv);
            Target = new TargetTrack(best, now);
            _holdAccum = 0; _holdStart = now;
            _poseBrokenSince = _poseUnknownSince = null;
            _challengerSince = null;
            Log.Write("[FOCUS] closer person took over the focusing step");
        }
    }

    void ResetCandidate(string why)
    {
        Target = null;
        _holdAccum = 0;
        _poseBrokenSince = _poseUnknownSince = null;
        _challengerSince = null;
        Log.Write($"[FOCUS] focusing reset — {why}");
    }

    // ── Locked: only the focused person drives the game ──────────────────────

    BodyState Locked(IReadOnlyList<Person> dets, Mat? hsv, int w, int h, double now)
    {
        var t = Target!;
        var me = t.Step(dets, _motion, hsv, w, h, now);
        _others = dets.Where(d => !ReferenceEquals(d, me)).ToList();

        if (me == null)
        {
            double lost = t.LostFor(now);
            if (t.ExitLike && lost >= _cfg.LostGraceSec) return Defocus("left the frame", now);
            if (!t.ExitLike && lost >= _cfg.OcclusionSec) return Defocus("hidden too long", now);
            _defocusSince = null;
            return new BodyState { Phase = Phase.Locked, Focused = false };   // inputs released
        }

        var p = t.Current;
        float torso = t.Torso;

        // defocus pose: both hands up
        bool handsUp = Gestures.IsHandsUp(p, torso) == true;
        if (handsUp)
        {
            _defocusSince ??= now;
            if (now - _defocusSince >= _cfg.DefocusHoldSec) return Defocus("hands up", now);
        }
        else _defocusSince = null;
        float defocusProg = handsUp ? (float)Math.Clamp((now - _defocusSince!.Value) / _cfg.DefocusHoldSec, 0, 1) : 0;

        // anatomical → screen mapping (the frame is flipped when mirrored = false)
        float screenLeft  = Gestures.ArmAngle(p, Kp.RSho, Kp.RWri, Kp.RHip, w, h);
        float screenRight = Gestures.ArmAngle(p, Kp.LSho, Kp.LWri, Kp.LHip, w, h);
        LeftFold  = Gestures.ElbowCosNorm(p, Kp.LSho, Kp.LElb, Kp.LWri, w, h);
        RightFold = Gestures.ElbowCosNorm(p, Kp.RSho, Kp.RElb, Kp.RWri, w, h);
        bool bothFolded = p.Ok(Kp.LElb, Kp.LWri, Kp.RElb, Kp.RWri)
                          && LeftFold < FoldThresh && RightFold < FoldThresh;

        bool tpose = Gestures.IsTPose(p, h);
        bool leftActive  = p.Ok(Kp.RWri) && screenLeft  >= CamAngleAct && !tpose;
        bool rightActive = p.Ok(Kp.LWri) && screenRight >= CamAngleAct && !tpose;
        bool both = leftActive && rightActive;
        bool marching = _march.Update(p, torso, now);

        var g = Gesture.None;
        if (handsUp) g |= Gesture.HandsUp;
        else
        {
            if (tpose) g |= Gesture.TPose;
            if (leftActive && !both) g |= Gesture.LeftRaised;
            if (rightActive && !both) g |= Gesture.RightRaised;
            if (bothFolded) g |= Gesture.HandsFold;
            if (marching) g |= bothFolded ? Gesture.WalkFwd : Gesture.WalkBack;
        }

        return new BodyState
        {
            Phase = Phase.Locked,
            Focused = true,
            Gestures = g,
            LeftRaise = screenLeft,
            RightRaise = screenRight,
            CamLeftSpeed  = !handsUp && leftActive  && !both ? Speed(screenLeft)  : 0,
            CamRightSpeed = !handsUp && rightActive && !both ? Speed(screenRight) : 0,
            DefocusProgress = defocusProg,
        };
    }

    BodyState Defocus(string why, double now)
    {
        _cooldownUntil = now + DefocusCooldownSec;
        Phase = Phase.Idle;
        Target = null;
        _defocusSince = null;
        _holdAccum = 0;
        _march.Reset();
        Log.Write($">>> DEFOCUS ({why}) <<<");
        return new BodyState { Phase = Phase.Idle };
    }

    static float Speed(float angle)
    {
        if (angle < CamAngleMin) return 0;
        if (angle >= CamAngleMax) return 1;
        return (angle - CamAngleMin) / (CamAngleMax - CamAngleMin);
    }
}
