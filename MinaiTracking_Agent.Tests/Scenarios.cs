using System.Numerics;
using MinaiAgent;
using MinaiAgent.Tracking;
using MinaiAgent.Vision;

namespace MinaiAgent.Tests;

enum Pose { Soldier, Relaxed, HandsUp, HandsUpNoWrists, HandsChest, LeftArmUp, Walking }

/// <summary>Synthetic people and a 20 fps simulation loop around FocusManager.</summary>
static class Sim
{
    public const int W = 1280, H = 720;
    public static double Fps = 20;
    public static double Dt => 1 / Fps;
    static readonly Random Rng = new(7);

    /// <summary>A person facing the camera; feet at footY, box height h, clothes colour id.</summary>
    public static Person Body(float cx, float h, int colour, Pose pose = Pose.Relaxed,
                              float liftL = 0, float liftR = 0, float footY = 690)
    {
        float top = footY - h;
        var p = new Person { Score = 0.9f };
        void Set(int k, float x, float y) { p.P[k] = new(x + J(h), top + y * h + J(h)); p.C[k] = 0.9f; }

        float lsx = cx - 0.11f * h, rsx = cx + 0.11f * h;     // screen-left = anatomical left (flipped view)
        Set(Kp.Nose, cx, 0.07f);
        Set(1, cx - 0.02f * h, 0.06f); Set(2, cx + 0.02f * h, 0.06f); Set(3, cx - 0.04f * h, 0.07f); Set(4, cx + 0.04f * h, 0.07f);
        Set(Kp.LSho, lsx, 0.20f); Set(Kp.RSho, rsx, 0.20f);
        Set(Kp.LHip, cx - 0.06f * h, 0.52f); Set(Kp.RHip, cx + 0.06f * h, 0.52f);
        Set(Kp.LKne, cx - 0.06f * h, 0.73f - 0.14f * liftL); Set(Kp.RKne, cx + 0.06f * h, 0.73f - 0.14f * liftR);
        Set(Kp.LAnk, cx - 0.06f * h, 0.95f - 0.16f * liftL); Set(Kp.RAnk, cx + 0.06f * h, 0.95f - 0.16f * liftR);

        switch (pose)
        {
            case Pose.Soldier:
                Set(Kp.LElb, lsx - 0.01f * h, 0.36f); Set(Kp.LWri, lsx, 0.50f);
                Set(Kp.RElb, rsx + 0.01f * h, 0.36f); Set(Kp.RWri, rsx, 0.50f);
                break;
            case Pose.Relaxed:     // arms clearly away from the body — not a soldier pose
                Set(Kp.LElb, lsx - 0.07f * h, 0.35f); Set(Kp.LWri, lsx - 0.18f * h, 0.46f);
                Set(Kp.RElb, rsx + 0.07f * h, 0.35f); Set(Kp.RWri, rsx + 0.18f * h, 0.46f);
                break;
            case Pose.Walking:     // arms swinging forward/back, bent
                Set(Kp.LElb, lsx - 0.03f * h, 0.35f); Set(Kp.LWri, lsx + 0.03f * h, 0.42f);
                Set(Kp.RElb, rsx + 0.03f * h, 0.35f); Set(Kp.RWri, rsx - 0.03f * h, 0.42f);
                break;
            case Pose.HandsUp:
            case Pose.HandsUpNoWrists:   // hands above the top of the frame: wrists not detected
                Set(Kp.LElb, lsx - 0.03f * h, 0.07f); Set(Kp.LWri, lsx - 0.01f * h, -0.06f);
                Set(Kp.RElb, rsx + 0.03f * h, 0.07f); Set(Kp.RWri, rsx + 0.01f * h, -0.06f);
                if (pose == Pose.HandsUpNoWrists) p.C[Kp.LWri] = p.C[Kp.RWri] = 0.05f;
                break;
            case Pose.HandsChest:
                Set(Kp.LElb, lsx - 0.03f * h, 0.38f); Set(Kp.LWri, cx - 0.05f * h, 0.30f);
                Set(Kp.RElb, rsx + 0.03f * h, 0.38f); Set(Kp.RWri, cx + 0.05f * h, 0.30f);
                break;
            case Pose.LeftArmUp:   // screen-left arm (anatomical right) raised sideways
                Set(Kp.LElb, lsx - 0.01f * h, 0.36f); Set(Kp.LWri, lsx, 0.50f);
                Set(Kp.RElb, rsx + 0.12f * h, 0.12f); Set(Kp.RWri, rsx + 0.22f * h, 0.03f);
                break;
        }
        // like the real detector, the box encloses every joint
        float x1 = p.P.Min(v => v.X), x2 = p.P.Max(v => v.X), y1 = p.P.Min(v => v.Y);
        p.Box = new Box(x1 - 0.03f * h, Math.Min(y1, top) - 0.02f * h, x2 + 0.03f * h, footY);
        p.Hist = Colour(colour);
        return p;
    }

    static float J(float h) => (float)(Rng.NextDouble() - 0.5) * 0.008f * h;

    public static float[] Colour(int id)
    {
        var h = new float[Appearance.Length];
        for (int i = 0; i < 8; i++) { h[(id * 16 + i) % 144] = 1f / 16; h[144 + (id * 16 + i) % 144] = 1f / 16; }
        return h;
    }

    public static AgentConfig Cfg() => new() { LockHoldSec = 3, LostGraceSec = 0.6f, OcclusionSec = 3, DefocusHoldSec = 1 };

    /// <summary>Runs `frames(t)` for `seconds`, calling `check` after each update.</summary>
    public static double Run(FocusManager fm, double t0, double seconds, Func<double, List<Person>> frames,
                             Action<double, BodyState>? check = null)
    {
        double t = t0;
        for (; t < t0 + seconds - 1e-9; t += Dt)
        {
            var st = fm.Update(frames(t), null, W, H, t);
            check?.Invoke(t, st);
        }
        return t;
    }

    /// <summary>Holds the soldier pose until focused; returns the time focus was taken (the sim stops there).</summary>
    public static double Focus(FocusManager fm, float cx = 640, float h = 500, int colour = 1)
    {
        for (double t = 0; t < 5; t += Dt)
            if (fm.Update(new List<Person> { Body(cx, h, colour, Pose.Soldier) }, null, W, H, t).Phase == Phase.Locked)
                return t + Dt;
        return -1;
    }
}

static class Scenarios
{
    static int _fail;
    static void Check(bool ok, string what)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}");
        if (!ok) _fail++;
    }

    public static int RunAll()
    {
        Section("1. Soldier pose → focus after lock_hold");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t = Sim.Focus(fm);
            Check(t >= 3.0 && t <= 3.0 + 4 * Sim.Dt, $"focused at {t:0.00}s");
        }

        Section("2. Closer passer-by crosses in front during focusing");
        {
            var fm = new FocusManager(Sim.Cfg());
            double locked = -1; bool wrongTarget = false;
            Sim.Run(fm, 0, 6, t =>
            {
                float px = 150 + (float)t * 500;                       // walks left → right
                var list = new List<Person> { Sim.Body(px, 560, 2, Pose.Walking) };
                if (Math.Abs(px - 640) > 60) list.Add(Sim.Body(640, 500, 1, Pose.Soldier));  // hidden when right in front
                return list;
            }, (t, st) =>
            {
                if (locked < 0 && st.Phase == Phase.Locked) locked = t;
                if (fm.Target is { IsLost: false } tr && Math.Abs(tr.Box.Cx - 640) > 40) wrongTarget = true;
            });
            Check(locked > 0, $"still focused on the player (at {locked:0.00}s)");
            Check(!wrongTarget, "candidate never jumped to the passer-by");
        }

        Section("3. Background person in soldier pose first, then the closer player");
        {
            var fm = new FocusManager(Sim.Cfg());
            double locked = -1;
            Sim.Run(fm, 0, 6, t =>
            {
                var list = new List<Person> { Sim.Body(300, 300, 3, Pose.Soldier) };
                list.Add(Sim.Body(800, 500, 1, t >= 1 ? Pose.Soldier : Pose.Relaxed));
                return list;
            }, (t, st) => { if (locked < 0 && st.Phase == Phase.Locked) locked = t; });
            Check(locked > 0 && fm.Target != null && Math.Abs(fm.Target.Box.Cx - 800) < 30,
                  $"focus went to the closer player (locked at {locked:0.00}s)");
        }

        Section("4. While playing: someone in other clothes walks in front");
        Occlusion(passerColour: 2, passerH: 560, "different clothes, closer");

        Section("5. While playing: same clothes, same size walks in front (worst case)");
        Occlusion(passerColour: 1, passerH: 500, "identical clothes");

        Section("6. Player walks out of frame — others stay, no refocus");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm, cx: 640);
            double defocusAt = -1, relockAt = -1;
            Sim.Run(fm, t0, 7, t =>
            {
                double el = t - t0;                                    // accelerates over 0.3 s, then 600 px/s left
                float cx = 640 - (float)(el < 0.3 ? 1000 * el * el : 90 + (el - 0.3) * 600);
                var list = new List<Person> { Sim.Body(1000, 480, 4, Pose.Soldier), Sim.Body(1150, 450, 5, Pose.Relaxed) };
                if (cx > 40) list.Add(Sim.Body(cx, 500, 1, Pose.Relaxed));
                return list;
            }, (t, st) =>
            {
                if (defocusAt < 0 && st.Phase == Phase.Idle) defocusAt = t;
                if (defocusAt > 0 && relockAt < 0 && st.Phase == Phase.Locked) relockAt = t;
            });
            double goneAt = t0 + 0.3 + (640 - 40 - 90) / 600.0;
            Check(defocusAt > 0 && defocusAt - goneAt < 0.7 + 2 * Sim.Dt, $"defocused {defocusAt - goneAt:0.00}s after leaving");
            Check(relockAt < 0 || relockAt - defocusAt >= 1.5 + 3.0 - 0.05,
                  relockAt < 0 ? "nobody was auto-focused" : $"only a deliberate new soldier pose re-focused ({relockAt - defocusAt:0.0}s later)");
        }

        Section("7. Both hands up defocus; hands at chest, one arm up, T-pose do not");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm);
            bool stillLocked = true;
            double t1 = Sim.Run(fm, t0, 3, _ => new() { Sim.Body(640, 500, 1, Pose.HandsChest) },
                                (_, st) => stillLocked &= st.Phase == Phase.Locked);
            Check(stillLocked, "hands at chest kept focus");
            double defocusAt = -1;
            double t2 = Sim.Run(fm, t1, 3, _ => new() { Sim.Body(640, 500, 1, Pose.LeftArmUp) },
                                (_, st) => stillLocked &= st.Phase == Phase.Locked);
            Check(stillLocked, "one arm up (camera turn) kept focus");
            Sim.Run(fm, t2, 1.5, _ => new() { Sim.Body(640, 500, 1, Pose.HandsUp) },
                    (t, st) => { if (defocusAt < 0 && st.Phase == Phase.Idle) defocusAt = t; });
            Check(defocusAt > 0 && defocusAt - t2 >= 0.95 && defocusAt - t2 <= 1.0 + 3 * Sim.Dt, $"both hands up → defocus after {defocusAt - t2:0.00}s");

            var fm2 = new FocusManager(Sim.Cfg());
            double u0 = Sim.Focus(fm2), off = -1;
            Sim.Run(fm2, u0, 1.5, _ => new() { Sim.Body(640, 500, 1, Pose.HandsUpNoWrists) },
                    (t, st) => { if (off < 0 && st.Phase == Phase.Idle) off = t; });
            Check(off > 0, $"hands up with wrists out of frame → defocus after {off - u0:0.00}s");
        }

        Section("8. Player hidden in the middle too long → defocus, nobody else taken");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm);
            double defocusAt = -1; bool other = false;
            Sim.Run(fm, t0, 4, t => new() { Sim.Body(900, 520, 2, Pose.Soldier) },
                    (t, st) =>
                    {
                        if (defocusAt < 0 && st.Phase == Phase.Idle) defocusAt = t;
                        if (st.Phase == Phase.Locked && st.Focused) other = true;
                    });
            Check(defocusAt > 0 && Math.Abs(defocusAt - t0 - 3.0) < 0.15, $"defocus after {defocusAt - t0:0.00}s hidden");
            Check(!other, "the other person never drove the game");
        }

        Section("9. A neighbour's joint leaks into the player's skeleton for 2 frames");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm);
            bool raised = false;
            int frame = 0;
            Sim.Run(fm, t0, 1, t =>
            {
                var me = Sim.Body(640, 500, 1, Pose.Soldier);
                var nb = Sim.Body(800, 500, 2, Pose.LeftArmUp);
                if (frame is 5 or 6) me.P[Kp.RWri] = nb.P[Kp.RWri];      // detector grabbed the neighbour's wrist
                frame++;
                return new() { me, nb };
            }, (_, st) => raised |= st.Has(Gesture.LeftRaised));
            Check(!raised, "no phantom camera turn");
        }

        Section("10. Slow high-knee marching keeps walking");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm);
            int walk = 0, total = 0;
            Sim.Run(fm, t0, 4, t =>
            {
                double ph = (t - t0) % 1.2;                            // 0.6 s per leg, knee held high
                float l = ph < 0.6 ? (float)Math.Sin(ph / 0.6 * Math.PI) : 0;
                float r = ph >= 0.6 ? (float)Math.Sin((ph - 0.6) / 0.6 * Math.PI) : 0;
                return new() { Sim.Body(640, 500, 1, Pose.Relaxed, liftL: l * 1.6f, liftR: r * 1.6f) };
            }, (t, st) =>
            {
                if (t - t0 < 0.4) return;
                total++;
                if (st.Has(Gesture.WalkFwd) || st.Has(Gesture.WalkBack)) walk++;
            });
            Check(walk >= total * 0.95, $"walking in {walk}/{total} frames");
        }

        Section("11. Duplicate box for the same body is recognised");
        {
            var a = Sim.Body(640, 500, 1, Pose.Soldier);
            var b = a.Clone(); b.Box = new Box(a.Box.X1, a.Box.Y1, a.Box.X2, a.Box.Y1 + a.Box.H * 0.6f);
            var c = Sim.Body(700, 500, 2, Pose.Soldier);
            Check(PoseDetector.SameSkeleton(a, b), "same body → duplicate");
            Check(!PoseDetector.SameSkeleton(a, c), "overlapping different people → kept");
        }

        Section("12. Crowd: 6 people wander around the player for 20 s (10 random runs)");
        int seeds = int.TryParse(Environment.GetEnvironmentVariable("CROWD_SEEDS"), out var n) ? n : 10;
        for (int seed = 1; seed <= seeds; seed++) Crowd(seed);

        Section("13. Player turns the camera and T-poses while a neighbour overlaps");
        {
            var fm = new FocusManager(Sim.Cfg());
            double t0 = Sim.Focus(fm);
            int frames = 0, focused = 0, turned = 0, tposed = 0;
            Sim.Run(fm, t0, 4, t =>
            {
                double ph = t - t0;
                var me = ph < 2 ? Sim.Body(640, 500, 1, Pose.LeftArmUp) : Sim.Body(640, 500, 1, Pose.Soldier);
                if (ph >= 2) { me = TPose(me); }
                return new() { me, Sim.Body(760, 520, 2, Pose.Walking) };
            }, (t, st) =>
            {
                frames++;
                if (st.Focused) focused++;
                if (st.Has(Gesture.LeftRaised)) turned++;
                if (st.Has(Gesture.TPose)) tposed++;
            });
            Check(focused == frames, $"player tracked in {focused}/{frames} frames");
            Check(turned > frames * 0.4 && tposed > frames * 0.4, $"turn frames {turned}, T-pose frames {tposed}");
        }

        Console.WriteLine();
        Console.WriteLine(_fail == 0 ? "ALL SCENARIOS PASSED" : $"{_fail} CHECK(S) FAILED");
        return _fail;
    }

    static void Occlusion(int passerColour, float passerH, string label)
    {
        var fm = new FocusManager(Sim.Cfg());
        double t0 = Sim.Focus(fm);
        bool phaseOk = true, wrong = false, focusedAfter = false;
        Sim.Run(fm, t0, 4, t =>
        {
            float px = 100 + (float)(t - t0) * 400;                    // crosses at ~1.35 s, gone at ~3 s
            var list = new List<Person> { Sim.Body(px, passerH, passerColour, Pose.Walking) };
            if (Math.Abs(px - 640) > 70) list.Add(Sim.Body(640, 500, 1, Pose.Relaxed));
            return list;
        }, (t, st) =>
        {
            phaseOk &= st.Phase == Phase.Locked;
            if (fm.Target is { IsLost: false } tr && Math.Abs(tr.Box.Cx - 640) > 40) wrong = true;
            if (t - t0 > 3.5) focusedAfter |= st.Focused;
        });
        Check(phaseOk, $"{label}: focus kept");
        Check(!wrong, $"{label}: never switched to the passer-by");
        Check(focusedAfter, $"{label}: player controls again afterwards");
    }

    static Person TPose(Person p)
    {
        float h = p.Box.H;
        var ls = p.P[Kp.LSho]; var rs = p.P[Kp.RSho];
        p.P[Kp.LElb] = ls + new Vector2(-0.12f * h, 0); p.P[Kp.LWri] = ls + new Vector2(-0.24f * h, 0);
        p.P[Kp.RElb] = rs + new Vector2(0.12f * h, 0);  p.P[Kp.RWri] = rs + new Vector2(0.24f * h, 0);
        p.Box = new Box(ls.X - 0.27f * h, p.Box.Y1, rs.X + 0.27f * h, p.Box.Y2);
        return p;
    }

    /// <summary>Random walkers cross in front of / behind the player; one wears the same clothes.</summary>
    static string _last = "";  // reset per run below
    static void Crowd(int seed)
    {
        var rng = new Random(seed);
        _last = "";
        var fm = new FocusManager(Sim.Cfg());
        double t0 = Sim.Focus(fm);
        var walkers = Enumerable.Range(0, 6).Select(i => new
        {
            X0 = (float)rng.Next(-200, 1480), Speed = (float)(rng.Next(0, 2) * 2 - 1) * rng.Next(150, 550),
            H = (float)rng.Next(280, 620), Colour = i == 0 ? 1 : 2 + i, Pose = i % 2 == 0 ? Pose.Walking : Pose.Soldier,
        }).ToArray();

        bool wrong = false, lostFocus = false;
        int hiddenFrames = 0, focusedFrames = 0;
        Sim.Run(fm, t0, 20, t =>
        {
            double ph = t - t0;
            var list = new List<Person>();
            bool hidden = false;
            foreach (var w in walkers)
            {
                float x = w.X0 + w.Speed * (float)ph;
                x = ((x % 1680) + 1680) % 1680 - 200;                // wrap around the frame
                if (x < -100 || x > 1380) continue;
                list.Add(Sim.Body(x, w.H, w.Colour, w.Pose, footY: 690 - (500 - w.H) * 0.15f));
                if (w.H > 500 && Math.Abs(x - 640) < 70) hidden = true;   // closer walker covers the player
            }
            if (hidden) hiddenFrames++;
            else
            {
                double m = ph % 1.0;                                  // player marches in place
                list.Add(Sim.Body(640, 500, 1, Pose.Relaxed, liftL: m < 0.5 ? 1 : 0, liftR: m >= 0.5 ? 1 : 0));
            }
            return list;
        }, (t, st) =>
        {
            if (st.Phase != Phase.Locked) lostFocus = true;
            if (st.Focused) focusedFrames++;
            if (Environment.GetEnvironmentVariable("CROWD_TRACE") == $"{seed}@{Sim.Fps}" && t - t0 >= double.Parse(Environment.GetEnvironmentVariable("TR_FROM") ?? "0") && t - t0 < double.Parse(Environment.GetEnvironmentVariable("TR_TO") ?? "1"))
                Console.WriteLine($"    t={t - t0:0.00} target lost={fm.Target?.IsLost} cx={fm.Target?.Box.Cx:0} focused={st.Focused} others: " +
                                  string.Join(" ", fm.Others.Select(o => $"{o.Box.Cx:0}/{o.Box.H:0}")));
            if (fm.Target is { IsLost: false } tr && Math.Abs(tr.Box.Cx - 640) > 60 && !wrong)
            {
                wrong = true;
                if (Environment.GetEnvironmentVariable("CROWD_DEBUG") == "1")
                    Console.WriteLine($"    switch at {t - t0:0.00}s: target box cx={tr.Box.Cx:0} h={tr.Box.H:0}; prev frame: {_last}");
            }
            _last = string.Join(" | ", (fm.Others).Select(o => $"cx={o.Box.Cx:0} h={o.Box.H:0}")) + $" || target lost={fm.Target?.IsLost} cx={fm.Target?.Box.Cx:0}";
        });
        int total = (int)(20 * Sim.Fps);
        if (wrong || lostFocus) Console.WriteLine($"    wrong={wrong} lostFocus={lostFocus}");
        Check(!wrong && !lostFocus,
              $"seed {seed}: no switch, focus kept (player controlled {focusedFrames}/{total} frames, covered {hiddenFrames})");
    }

    static void Section(string s) => Console.WriteLine("\n" + s);
}
