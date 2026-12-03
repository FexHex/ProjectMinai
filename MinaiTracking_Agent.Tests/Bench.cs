using System.Diagnostics;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace MinaiAgent.Tests;

/// <summary>Raw ONNX Runtime timing for different session setups (dotnet run -- bench).</summary>
static class Bench
{
    public static void Run(string model)
    {
        foreach (var be in new[] { "directml", "cpu" })
        {
            using var det = new MinaiAgent.Vision.PoseDetector(model, be, 640, 0.35f);
            foreach (var (w, h) in new[] { (640, 480), (1280, 720), (810, 1080) })
            {
                using var f = new OpenCvSharp.Mat(h, w, OpenCvSharp.MatType.CV_8UC3, OpenCvSharp.Scalar.All(90));
                det.Detect(f); det.Detect(f);
                var sw0 = Stopwatch.StartNew();
                for (int i = 0; i < 10; i++) det.Detect(f);
                Console.WriteLine($"  detector {be,-8} {w}x{h}: {sw0.Elapsed.TotalMilliseconds / 10:0} ms");
            }
        }
        var x = new float[3 * 640 * 480];
        new Random(1).NextBytes(new byte[1]);
        for (int i = 0; i < x.Length; i++) x[i] = (i % 255) / 255f;

        foreach (var (name, make) in new (string, Func<SessionOptions>)[]
        {
            ("dml default", () => { var o = new SessionOptions(); o.AppendExecutionProvider_DML(0); return o; }),
            ("dml seq+nomem", () => { var o = new SessionOptions { EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL }; o.AppendExecutionProvider_DML(0); return o; }),
            ("dml opt=all", () => { var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, EnableMemoryPattern = false, ExecutionMode = ExecutionMode.ORT_SEQUENTIAL }; o.AppendExecutionProvider_DML(0); return o; }),
            ("cpu", () => new SessionOptions()),
        })
        {
            using var s = new InferenceSession(model, make());
            var t = new DenseTensor<float>(x, new[] { 1, 3, 640, 480 });
            var inp = new[] { NamedOnnxValue.CreateFromTensor("images", t) };
            for (int i = 0; i < 2; i++) using (s.Run(inp)) { }
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) using (s.Run(inp)) { }
            Console.WriteLine($"  {name,-14} {sw.Elapsed.TotalMilliseconds / 10:0} ms");
        }
    }
}
