using MinaiAgent.Tracking;
using MinaiAgent.Vision;
using OpenCvSharp;

namespace MinaiAgent.IO;

/// <summary>Debug overlay drawn on the camera frame that is streamed to the mod.</summary>
public static class Hud
{
    static readonly Scalar Green = new(80, 255, 0), Amber = new(0, 210, 255), Grey = new(140, 140, 140);

    public static void Draw(Mat frame, FocusManager fm, string backend)
    {
        int w = frame.Width;
        foreach (var o in fm.Others) DrawPerson(frame, o, Grey, 1);

        var t = fm.Target;
        if (t != null && !t.IsLost)
            DrawPerson(frame, t.Current, fm.Phase == Phase.Locked ? Green : Amber, 3, t.Box);

        var st = fm.State;
        string title = fm.Phase == Phase.Locked
            ? (st.Focused ? "FOCUSED" : t?.ExitLike == true ? "FOCUSED - LEFT FRAME?" : "FOCUSED - HIDDEN, WAITING")
            : t != null ? "FOCUSING..." : "WAITING - hold soldier pose to focus";
        Text(frame, title, 10, 35, 0.7, fm.Phase == Phase.Locked ? Green : new Scalar(200, 200, 200), 2);
        Text(frame, backend.ToUpperInvariant(), w - 120, 30, 0.6, Amber, 2);

        if (fm.Phase == Phase.Idle)
        {
            if (st.LockProgress > 0) Bar(frame, st.LockProgress, Amber);
            return;
        }

        var gs = string.Join(", ", Enum.GetValues<Gesture>().Where(g => g != Gesture.None && st.Has(g)));
        Text(frame, $"Gestures: {(gs.Length > 0 ? gs : "NONE")}", 10, 65, 0.55, new Scalar(255, 220, 150), 1);
        Text(frame, $"L {st.LeftRaise:0} spd:{st.CamLeftSpeed:0.00}  R {st.RightRaise:0} spd:{st.CamRightSpeed:0.00}",
             10, 90, 0.48, new Scalar(0, 200, 200), 1);
        Text(frame, $"fold L:{fm.LeftFold:0.00} R:{fm.RightFold:0.00}  lift L:{fm.March.Lift[0]:0.00} R:{fm.March.Lift[1]:0.00} steps={fm.March.Steps}",
             10, 112, 0.45, new Scalar(0, 180, 200), 1);
        if (t?.Contested == true) Text(frame, "someone overlaps - ignoring their joints", 10, 134, 0.45, Amber, 1);

        if (st.Has(Gesture.HandsUp)) Text(frame, "HANDS UP - releasing focus", 10, 160, 0.65, new Scalar(80, 180, 255), 2);
        else if (st.Has(Gesture.WalkFwd)) Text(frame, ">> FORWARD <<", 10, 160, 0.65, new Scalar(80, 255, 80), 2);
        else if (st.Has(Gesture.WalkBack)) Text(frame, ">> BACKWARD <<", 10, 160, 0.65, new Scalar(255, 80, 80), 2);
        if (st.DefocusProgress > 0) Bar(frame, st.DefocusProgress, new Scalar(80, 180, 255));
    }

    static void DrawPerson(Mat f, Person p, Scalar col, int th, Box? box = null)
    {
        var b = box ?? p.Box;
        Cv2.Rectangle(f, new Point((int)b.X1, (int)b.Y1), new Point((int)b.X2, (int)b.Y2), col, th == 1 ? 1 : 2);
        foreach (var (a, c) in Kp.Skeleton)
            if (p.Ok(a) && p.Ok(c))
                Cv2.Line(f, new Point((int)p.P[a].X, (int)p.P[a].Y), new Point((int)p.P[c].X, (int)p.P[c].Y), col, th);
        for (int k = 0; k < Kp.Count; k++)
            if (p.Ok(k)) Cv2.Circle(f, new Point((int)p.P[k].X, (int)p.P[k].Y), 2 + th, col, -1);
    }

    static void Bar(Mat f, float prog, Scalar col)
    {
        int bw = (int)(f.Width * 0.4), bx = (f.Width - bw) / 2, by = f.Height - 50;
        Cv2.Rectangle(f, new Rect(bx, by, bw, 20), new Scalar(50, 50, 50), -1);
        Cv2.Rectangle(f, new Rect(bx, by, (int)(bw * Math.Clamp(prog, 0, 1)), 20), col, -1);
    }

    static void Text(Mat f, string s, int x, int y, double scale, Scalar col, int th) =>
        Cv2.PutText(f, s, new Point(x, y), HersheyFonts.HersheySimplex, scale, col, th, LineTypes.AntiAlias);
}
