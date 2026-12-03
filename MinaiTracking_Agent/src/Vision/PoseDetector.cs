using System.Runtime.InteropServices;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using OpenCvSharp;

namespace MinaiAgent.Vision;

/// <summary>
/// YOLO26-pose (ONNX, output [1, 56, N]: cx cy w h score + 17×(x y conf)) on ONNX Runtime.
/// Backend chain: cuda → directml → cpu; the first that loads and passes a warm-up run is used.
/// </summary>
public sealed class PoseDetector : IDisposable
{
    const float NmsIoU = 0.6f;
    const int   MaxDet = 30;

    static readonly Dictionary<string, string[]> Chain = new()
    {
        ["cuda"]     = new[] { "cuda", "directml", "cpu" },
        ["directml"] = new[] { "directml", "cpu" },
        ["cpu"]      = new[] { "cpu" },
    };

    readonly InferenceSession _session;
    readonly string _inputName;
    readonly int _imgsz;
    readonly float _conf;
    public string Backend { get; }

    // letterbox state for the current camera resolution
    int _srcW = -1, _srcH = -1, _inW, _inH, _padX, _padY;
    float _scale;
    float[] _input = Array.Empty<float>();

    public PoseDetector(string modelPath, string backend, int imgsz, float conf)
    {
        _imgsz = Math.Clamp(imgsz / 32 * 32, 192, 1280);
        _conf  = conf;
        if (!File.Exists(modelPath)) throw new FileNotFoundException("pose model missing", modelPath);

        var errors = new List<string>();
        foreach (string be in Chain.GetValueOrDefault(backend.ToLowerInvariant(), Chain["directml"]))
        {
            InferenceSession? s = null;
            try
            {
                s = new InferenceSession(modelPath, Options(be, _imgsz));
                _session   = s;
                _inputName = s.InputMetadata.Keys.First();
                Backend    = be;
                WarmUp();
                Log.Write($"[YOLO] backend: {be}  model: {Path.GetFileName(modelPath)}  imgsz: {_imgsz}");
                return;
            }
            catch (Exception e)
            {
                s?.Dispose();
                errors.Add($"{be}: {e.Message}");
                Log.Write($"[YOLO] backend {be} unavailable — {e.Message}");
            }
        }
        throw new InvalidOperationException("No inference backend could be started:\n" + string.Join("\n", errors));
    }

    static SessionOptions Options(string backend, int imgsz)
    {
        var so = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL };
        // fixed input shape: GPU providers (DirectML especially) compile one fast graph for it
        so.AddFreeDimensionOverrideByName("batch", 1);
        so.AddFreeDimensionOverrideByName("height", imgsz);
        so.AddFreeDimensionOverrideByName("width", imgsz);
        switch (backend)
        {
            case "cuda":
                so.AppendExecutionProvider_CUDA(0);
                break;
            case "directml":
                so.EnableMemoryPattern = false;                 // required by DirectML
                so.ExecutionMode = ExecutionMode.ORT_SEQUENTIAL;
                so.AppendExecutionProvider_DML(0);
                break;
            default:
                so.IntraOpNumThreads = Math.Max(1, Environment.ProcessorCount / 2);
                break;
        }
        return so;
    }

    void WarmUp()
    {
        using var blank = new Mat(480, 640, MatType.CV_8UC3, Scalar.All(0));
        Detect(blank);
    }

    public List<Person> Detect(Mat bgr)
    {
        PrepareInput(bgr);
        var tensor = new DenseTensor<float>(_input, new[] { 1, 3, _inH, _inW });
        using var results = _session.Run(new[] { NamedOnnxValue.CreateFromTensor(_inputName, tensor) });
        var output = (DenseTensor<float>)results.First().AsTensor<float>();
        return Decode(output.Buffer.Span, output.Dimensions[2]);
    }

    void PrepareInput(Mat bgr)
    {
        if (bgr.Width != _srcW || bgr.Height != _srcH)
        {
            _srcW  = bgr.Width; _srcH = bgr.Height;
            _scale = (float)_imgsz / Math.Max(_srcW, _srcH);
            int nw = (int)Math.Round(_srcW * _scale), nh = (int)Math.Round(_srcH * _scale);
            _inW = _inH = _imgsz;                                       // square — the session shape is fixed
            _padX = (_inW - nw) / 2;   _padY = (_inH - nh) / 2;
            _input = new float[3 * _inW * _inH];
        }

        using var resized = new Mat();
        Cv2.Resize(bgr, resized, new Size((int)Math.Round(_srcW * _scale), (int)Math.Round(_srcH * _scale)),
                   interpolation: InterpolationFlags.Linear);
        using var padded = new Mat();
        Cv2.CopyMakeBorder(resized, padded, _padY, _inH - resized.Height - _padY,
                           _padX, _inW - resized.Width - _padX, BorderTypes.Constant, new Scalar(114, 114, 114));
        using var f = new Mat();
        padded.ConvertTo(f, MatType.CV_32FC3, 1.0 / 255.0);
        Mat[] ch = Cv2.Split(f);                                     // B, G, R
        int plane = _inW * _inH;
        try
        {
            for (int c = 0; c < 3; c++)
                Marshal.Copy(ch[2 - c].Data, _input, c * plane, plane);  // → R, G, B planes
        }
        finally { foreach (var m in ch) m.Dispose(); }
    }

    List<Person> Decode(ReadOnlySpan<float> o, int n)
    {
        var cands = new List<Person>();
        for (int i = 0; i < n; i++)
        {
            float score = o[4 * n + i];
            if (score < _conf) continue;
            float cx = o[i], cy = o[n + i], w = o[2 * n + i], h = o[3 * n + i];
            var p = new Person
            {
                Score = score,
                Box = new Box(Ux(cx - w / 2), Uy(cy - h / 2), Ux(cx + w / 2), Uy(cy + h / 2)),
            };
            for (int k = 0; k < Kp.Count; k++)
            {
                int b = 5 + 3 * k;
                p.P[k] = new(Ux(o[b * n + i]), Uy(o[(b + 1) * n + i]));
                p.C[k] = o[(b + 2) * n + i];
            }
            cands.Add(p);
        }

        cands.Sort((a, b) => b.Score.CompareTo(a.Score));
        var keep = new List<Person>();
        foreach (var c in cands)
        {
            bool dup = false;
            foreach (var k in keep)
                if (Box.IoU(c.Box, k.Box) > NmsIoU || SameSkeleton(c, k)) { dup = true; break; }
            if (!dup) keep.Add(c);
            if (keep.Count >= MaxDet) break;
        }
        return keep;
    }

    /// <summary>Two boxes for one body (e.g. full + upper-body) share most joint positions.</summary>
    public static bool SameSkeleton(Person a, Person b)
    {
        if (Box.IoU(a.Box, b.Box) < 0.2f) return false;
        float tol = 0.04f * Math.Max(a.Box.H, b.Box.H);
        int both = 0, same = 0;
        for (int k = 0; k < Kp.Count; k++)
        {
            if (!a.Ok(k) || !b.Ok(k)) continue;
            both++;
            if (System.Numerics.Vector2.Distance(a.P[k], b.P[k]) < tol) same++;
        }
        return both >= 4 && same >= both * 0.7f;
    }

    float Ux(float x) => Math.Clamp((x - _padX) / _scale, 0, _srcW - 1);
    float Uy(float y) => Math.Clamp((y - _padY) / _scale, 0, _srcH - 1);

    public void Dispose() => _session.Dispose();
}
