using System.Diagnostics;
using MinaiAgent.Tests;
using MinaiAgent.Vision;
using OpenCvSharp;

if (args.FirstOrDefault() == "bench") { Bench.Run(Path.Combine(AppContext.BaseDirectory, "AgentModel", "yolo26n-pose.onnx")); return 0; }
int fails = Scenarios.RunAll();
Console.WriteLine("\n========== same scenarios at 10 fps (weak GPU) ==========");
Sim.Fps = double.TryParse(Environment.GetEnvironmentVariable("LOW_FPS"), out var lf) ? lf : 10;
fails += Scenarios.RunAll();

// Real model check: python-free inference on a reference photo, every backend.
string? img = args.FirstOrDefault();
string model = Path.Combine(AppContext.BaseDirectory, "AgentModel", "yolo26n-pose.onnx");
if (img != null && File.Exists(img))
{
    Console.WriteLine("\nModel check on " + Path.GetFileName(img));
    using var frame = Cv2.ImRead(img);
    foreach (var be in new[] { "cpu", "directml" })
    {
        using var det = new PoseDetector(model, be, 640, 0.35f);

        List<Person> people = det.Detect(frame);           // first run compiles the graph for this size
        var sw = Stopwatch.StartNew();
        for (int i = 0; i < 10; i++) people = det.Detect(frame);
        double ms = sw.Elapsed.TotalMilliseconds / 10;
        var best = people.OrderByDescending(p => p.Score).FirstOrDefault();
        Console.WriteLine($"  {det.Backend,-8} persons={people.Count}  {ms:0} ms/frame  " +
                          (best == null ? "" : $"best score {best.Score:0.00} nose ({best.P[0].X:0},{best.P[0].Y:0})"));
        if (people.Count < 4) fails++;
    }
}
return fails;
