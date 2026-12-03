using System.Diagnostics;
using MinaiAgent;
using MinaiAgent.IO;
using MinaiAgent.Tracking;
using MinaiAgent.Vision;
using OpenCvSharp;

Log.Open();
var cfg = AgentConfig.Load(args);
Log.Write($"[AGENT] camera {cfg.CameraId}, model {cfg.Model}, backend {cfg.Backend}, imgsz {cfg.Imgsz}");

try
{
    Run(cfg);
}
catch (Exception e)
{
    Log.Write("[FATAL] " + e);
    Environment.ExitCode = 1;
}

static void Run(AgentConfig cfg)
{
    using var detector = new PoseDetector(cfg.ModelPath, cfg.Backend, cfg.Imgsz, cfg.Conf);
    using var shm = new ShmWriter();
    int camIndex = CameraPicker.Resolve(cfg);
    using var cap = new VideoCapture(camIndex, VideoCaptureAPIs.DSHOW);
    if (!cap.IsOpened()) throw new InvalidOperationException($"camera {camIndex} cannot be opened");

    var focus = new FocusManager(cfg);
    var clock = Stopwatch.StartNew();
    var jpegParams = new ImageEncodingParam(ImwriteFlags.JpegQuality, cfg.FrameQuality);

    using var frame = new Mat();
    using var hsv = new Mat();
    using var small = new Mat();
    List<Person> people = new();
    long frameIdx = 0;

    byte cmd = 0;
    float lastLs = 0, lastRs = 0;
    const float SpeedDelta = 0.05f;

    while (cap.Read(frame) && !frame.Empty())
    {
        if (!cfg.Mirrored) Cv2.Flip(frame, frame, FlipMode.Y);
        int w = frame.Width, h = frame.Height;
        double now = clock.Elapsed.TotalSeconds;

        if (frameIdx % cfg.PoseSkip == 0)
        {
            people = detector.Detect(frame);
            if (people.Count > 0) Cv2.CvtColor(frame, hsv, ColorConversionCodes.BGR2HSV);
            focus.Update(people, people.Count > 0 ? hsv : null, w, h, now);
        }
        var st = focus.State;

        // ── commands ─────────────────────────────────────────────────────────
        if (st.Phase == Phase.Locked && st.Focused)
        {
            cmd = 0;
            if (st.Has(Gesture.WalkFwd))     cmd |= ShmWriter.CmdFwd;
            if (st.Has(Gesture.WalkBack))    cmd |= ShmWriter.CmdBack;
            if (st.Has(Gesture.LeftRaised))  cmd |= ShmWriter.CmdCamL;
            if (st.Has(Gesture.RightRaised)) cmd |= ShmWriter.CmdCamR;
            if (st.Has(Gesture.TPose))       cmd |= ShmWriter.CmdRmb;   // the mod fires on the rising edge
        }
        else
        {
            cmd = 0;
            lastLs = lastRs = 0;
        }

        if (Math.Abs(st.CamLeftSpeed - lastLs) >= SpeedDelta)  lastLs = st.CamLeftSpeed;
        if (Math.Abs(st.CamRightSpeed - lastRs) >= SpeedDelta) lastRs = st.CamRightSpeed;
        if (st.CamLeftSpeed == 0) lastLs = 0;
        if (st.CamRightSpeed == 0) lastRs = 0;

        shm.WriteState(cmd, st.Phase == Phase.Locked, st.Focused, lastLs, lastRs,
                       st.LockProgress, st.DefocusProgress);

        // ── stream ───────────────────────────────────────────────────────────
        Hud.Draw(frame, focus, detector.Backend);
        Cv2.Resize(frame, small, new Size(640, 360), interpolation: InterpolationFlags.Linear);
        Cv2.ImEncode(".jpg", small, out byte[] jpeg, jpegParams);
        shm.WriteFrame(jpeg);

        frameIdx++;
        if (frameIdx % 300 == 0) Log.Write($"[AGENT] {frameIdx / clock.Elapsed.TotalSeconds:0.0} fps avg");
    }
    Log.Write("[AGENT] camera stream ended");
}
