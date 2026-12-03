using DirectShowLib;

namespace MinaiAgent.IO;

/// <summary>
/// Turns the launcher's camera choice into an OpenCV DirectShow index. The index order can change
/// between processes (a camera plugged in later, USB re-enumeration), so the launcher sends the
/// unique device path and this process looks it up in its own DirectShow enumeration — the same
/// one OpenCV's DSHOW backend walks. Name, then raw index, are fallbacks.
/// </summary>
public static class CameraPicker
{
    public static int Resolve(AgentConfig cfg)
    {
        DsDevice[] devs;
        try { devs = DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice); }
        catch (Exception e)
        {
            Log.Write($"[CAM] enumeration failed ({e.Message}) — using index {cfg.CameraId}");
            return cfg.CameraId;
        }

        for (int i = 0; i < devs.Length; i++) Log.Write($"[CAM] {i}: {devs[i].Name}");

        if (cfg.CameraPath.Length > 0)
            for (int i = 0; i < devs.Length; i++)
                if (string.Equals(devs[i].DevicePath, cfg.CameraPath, StringComparison.OrdinalIgnoreCase))
                    return Chosen(i, devs, "device path");

        if (cfg.CameraName.Length > 0)
            for (int i = 0; i < devs.Length; i++)
                if (string.Equals(devs[i].Name, cfg.CameraName, StringComparison.OrdinalIgnoreCase))
                    return Chosen(i, devs, "name");

        if (cfg.CameraPath.Length > 0 || cfg.CameraName.Length > 0)
            Log.Write($"[CAM] selected camera '{cfg.CameraName}' not found — falling back to index {cfg.CameraId}");
        return cfg.CameraId;
    }

    static int Chosen(int i, DsDevice[] devs, string how)
    {
        Log.Write($"[CAM] using {i}: {devs[i].Name} (matched by {how})");
        return i;
    }
}
