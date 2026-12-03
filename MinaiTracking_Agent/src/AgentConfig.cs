using System.Text.Json;

namespace MinaiAgent;

/// <summary>Settings passed by the launcher as a JSON string (argv[0]) or read from config.json.</summary>
public sealed class AgentConfig
{
    public int    CameraId        { get; set; } = 0;
    public string CameraPath      { get; set; } = "";         // DirectShow device path — wins over the index
    public string CameraName      { get; set; } = "";
    public bool   Mirrored        { get; set; } = false;
    public string Model           { get; set; } = "lite";      // lite / full / heavy
    public string Backend         { get; set; } = "directml";  // cpu / directml / cuda
    public int    PoseSkip        { get; set; } = 1;
    public int    Imgsz           { get; set; } = 640;
    public float  Conf            { get; set; } = 0.35f;
    public float  LockHoldSec     { get; set; } = 3.0f;   // soldier pose hold → focus
    public float  LostGraceSec    { get; set; } = 0.6f;   // left the frame → defocus after this
    public float  OcclusionSec    { get; set; } = 3.0f;   // hidden behind someone → wait this long
    public float  DefocusHoldSec  { get; set; } = 1.0f;   // both hands up hold → defocus
    public float  WalkHoldSec     { get; set; } = 0.8f;
    public int    FrameQuality    { get; set; } = 55;

    public static string BaseDir => AppContext.BaseDirectory;

    static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy        = JsonNamingPolicy.SnakeCaseLower,
        PropertyNameCaseInsensitive = true,
        NumberHandling              = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString,
    };

    public static AgentConfig Load(string[] args)
    {
        var cfg = new AgentConfig();
        string file = Path.Combine(BaseDir, "config.json");
        if (File.Exists(file)) cfg = Merge(cfg, File.ReadAllText(file));
        if (args.Length > 0 && args[0].TrimStart().StartsWith('{')) cfg = Merge(cfg, args[0]);
        cfg.PoseSkip = Math.Max(1, cfg.PoseSkip);
        return cfg;
    }

    static AgentConfig Merge(AgentConfig baseCfg, string json)
    {
        try
        {
            // serialize current values, overlay the JSON keys, deserialize back
            var merged = JsonSerializer.SerializeToNode(baseCfg, Json)!.AsObject();
            foreach (var kv in System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject())
                merged[kv.Key] = kv.Value?.DeepClone();
            return merged.Deserialize<AgentConfig>(Json) ?? baseCfg;
        }
        catch (Exception e)
        {
            Log.Write($"[CFG] bad config ignored: {e.Message}");
            return baseCfg;
        }
    }

    /// <summary>AgentModel next to the exe, or one level up (shared by the DirectML and CUDA agents).</summary>
    public string ModelPath
    {
        get
        {
            string file = Model switch
            {
                "full"  => "yolo26m-pose.onnx",
                "heavy" => "yolo26x-pose.onnx",
                _       => "yolo26n-pose.onnx",
            };
            string local = Path.Combine(BaseDir, "AgentModel", file);
            string shared = Path.Combine(BaseDir, "..", "AgentModel", file);
            return File.Exists(local) || !File.Exists(shared) ? local : Path.GetFullPath(shared);
        }
    }
}

/// <summary>Console + agent.log next to the exe (the launcher runs the agent hidden).</summary>
public static class Log
{
    static readonly object Gate = new();
    static StreamWriter? _file;

    public static void Open()
    {
        try { _file = new StreamWriter(Path.Combine(AgentConfig.BaseDir, "agent.log"), false) { AutoFlush = true }; }
        catch { _file = null; }
    }

    public static void Write(string msg)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {msg}";
        lock (Gate)
        {
            Console.WriteLine(line);
            _file?.WriteLine(line);
        }
    }
}
