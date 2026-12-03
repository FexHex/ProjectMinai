using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Management;
using System.Windows;
using System.Windows.Input;
using DirectShowLib;

namespace Minai_Launcher
{
    public partial class MainWindow : Window
    {
        Process GameProcess     = null;
        Process TrackingProcess = null;

        public MainWindow()
        {
            InitializeComponent();
            InitRamSlider();
            PopulateCameraList();
        }

        private void InitRamSlider()
        {
            try
            {
                ulong totalBytes = 0;
                using (var searcher = new ManagementObjectSearcher("SELECT TotalPhysicalMemory FROM Win32_ComputerSystem"))
                    foreach (ManagementObject obj in searcher.Get())
                        totalBytes = (ulong)obj["TotalPhysicalMemory"];

                int totalMB = (int)(totalBytes / 1024 / 1024);
                // round down to nearest 1000 for clean tick marks
                int maxMB = (totalMB / 1000) * 1000;
                if (maxMB < 1000) maxMB = 1000;

                SliderRAM.Maximum = maxMB;
                SliderRAM.Value   = Math.Min(4000, maxMB);

                // Update the label grid: show quarter marks
                int q1 = maxMB / 4, q2 = maxMB / 2, q3 = maxMB * 3 / 4;
                LblRam1G.Text  = "1G";
                LblRam2G.Text  = $"{q1 / 1000}G";
                LblRam3G.Text  = $"{q2 / 1000}G";
                LblRam4G.Text  = $"{q3 / 1000}G";
                LblRamMax.Text = $"{maxMB / 1000}G";
            }
            catch { /* fallback: XAML defaults stay */ }
        }

        // ════════════════════════════════════════════════════════════════
        //  CAMERA ENUMERATION
        // ════════════════════════════════════════════════════════════════

        private void PopulateCameraList()
        {
            CmbCameraId.Items.Clear();

            List<DsDevice> cameras = GetConnectedCameras();
            _cameras = cameras;

            if (cameras.Count == 0)
            {
                TxtCameraStatus.Text       = "[WARNING]: NO CAMERA DEVICES DETECTED";
                TxtCameraStatus.Foreground = FindResource("BrushAccentDim") as System.Windows.Media.Brush;
                return;
            }

            for (int i = 0; i < cameras.Count; i++)
                CmbCameraId.Items.Add($"ID:{i} | {cameras[i].Name ?? "UNKNOWN_DEVICE"}");

            CmbCameraId.SelectedIndex = 0;
            TxtCameraStatus.Text       = $"[OK]: {cameras.Count} DEVICE(S) FOUND";
            TxtCameraStatus.Foreground = FindResource("BrushGreen") as System.Windows.Media.Brush;

            AppendLog($"[INFO]: Found {cameras.Count} camera device(s).");
        }

        List<DsDevice> _cameras = new List<DsDevice>();

        private List<DsDevice> GetConnectedCameras()
        {
            var result = new List<DsDevice>();
            try
            {
                result.AddRange(DsDevice.GetDevicesOfCat(FilterCategory.VideoInputDevice));
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR]: Camera scan failed — " + ex.Message);
            }
            return result;
        }

        public int GetSelectedCameraId()
        {
            return CmbCameraId.SelectedIndex < 0 ? 0 : CmbCameraId.SelectedIndex;
        }

        static string Json(string s) => s.Replace("\\", "\\\\").Replace("\"", "\\\"");

        /// <summary>Quotes one command-line argument so the receiving process gets it unchanged (CommandLineToArgvW rules).</summary>
        static string QuoteArg(string s)
        {
            var sb = new System.Text.StringBuilder("\"");
            int slashes = 0;
            foreach (char c in s)
            {
                if (c == '\\') { slashes++; continue; }
                if (c == '"') { sb.Append('\\', slashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', slashes); sb.Append(c); }
                slashes = 0;
            }
            sb.Append('\\', slashes * 2).Append('"');
            return sb.ToString();
        }

        private void BtnScanCameras_Click(object sender, RoutedEventArgs e)
        {
            AppendLog("[INFO]: Rescanning camera devices...");
            PopulateCameraList();
        }

        // ════════════════════════════════════════════════════════════════
        //  TRACKING CONFIG  —  builds JSON for MinaiAgent.exe
        // ════════════════════════════════════════════════════════════════

        private string GetModelName()
        {
            switch (CmbModel.SelectedIndex)
            {
                case 0:  return "lite";
                case 1:  return "full";
                default: return "heavy";
            }
        }

        // Agent falls back cuda → directml → cpu when the choice is unavailable
        private string GetBackendName()
        {
            switch (CmbBackend.SelectedIndex)
            {
                case 0:  return "cpu";
                case 2:  return "cuda";
                default: return "directml";
            }
        }

        /// <summary>
        /// CUDA has its own agent build (TrackingAgent_CUDA); it is used only when it is installed and
        /// an NVIDIA driver is present. Otherwise the DirectML build runs (it also covers NVIDIA GPUs).
        /// </summary>
        private string AgentPath(string rootDir)
        {
            string dml  = Path.Combine(rootDir, "TrackingAgent", "MinaiAgent.exe");
            string cuda = Path.Combine(rootDir, "TrackingAgent_CUDA", "MinaiAgent.exe");
            bool nvidia = File.Exists(Path.Combine(Environment.SystemDirectory, "nvcuda.dll"));
            if (GetBackendName() == "cuda" && File.Exists(cuda) && nvidia) return cuda;
            if (GetBackendName() == "cuda")
                AppendLog(nvidia ? "[INFO]: CUDA agent not installed, using DirectML" : "[INFO]: No NVIDIA driver, using DirectML");
            return dml;
        }

        private int GetImgSize()
        {
            int[] sizes = { 320, 480, 640, 960 };
            int i = CmbImgSize.SelectedIndex;
            return i >= 0 && i < sizes.Length ? sizes[i] : 640;
        }

        private string BuildTrackingConfig()
        {
            int    cameraId  = GetSelectedCameraId();
            var    camera    = cameraId < _cameras.Count ? _cameras[cameraId] : null;
            string camPath   = Json(camera?.DevicePath ?? "");
            string camName   = Json(camera?.Name ?? "");
            bool   mirrored  = ChkMirrored.IsChecked == true;
            string model     = GetModelName();
            string backend   = GetBackendName();
            int    poseSkip  = (int)Math.Round(SliderPoseSkip.Value);
            double lockHold  = Math.Round(SliderLockHold.Value, 1);
            double lostGrace = Math.Round(SliderLostGrace.Value, 1);
            double defocus   = Math.Round(SliderDefocusHold.Value, 1);
            double occlusion = Math.Round(SliderOcclusion.Value, 1);
            double walkHold  = Math.Round(SliderWalkHold.Value, 1);
            double conf      = Math.Round(SliderConf.Value, 2);
            int    imgSize   = GetImgSize();

            string B(bool v) => v ? "true" : "false";
            string D(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

            // the agent opens the camera by its unique device path; the index is only a fallback
            return $"{{\"camera_id\":{cameraId},\"camera_path\":\"{camPath}\",\"camera_name\":\"{camName}\"," +
                   $"\"mirrored\":{B(mirrored)}," +
                   $"\"model\":\"{model}\",\"backend\":\"{backend}\"," +
                   $"\"pose_skip\":{poseSkip}," +
                   $"\"lock_hold_sec\":{D(lockHold)},\"lost_grace_sec\":{D(lostGrace)}," +
                   $"\"defocus_hold_sec\":{D(defocus)},\"occlusion_sec\":{D(occlusion)}," +
                   $"\"walk_hold_sec\":{D(walkHold)}," +
                   $"\"conf\":{D(conf)},\"imgsz\":{imgSize}," +
                   $"\"frame_quality\":55}}";
        }

        // ════════════════════════════════════════════════════════════════
        //  SLIDER VALUE DISPLAYS
        // ════════════════════════════════════════════════════════════════

        private void SliderRAM_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtRamValue == null) return;
            TxtRamValue.Text = ((int)Math.Round(e.NewValue / 1000.0) * 1000).ToString();
        }

        private void SliderPoseSkip_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtPoseSkipValue == null) return;
            TxtPoseSkipValue.Text = ((int)Math.Round(e.NewValue)).ToString();
        }

        private void SliderLockHold_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            if (TxtLockHoldValue == null) return;
            TxtLockHoldValue.Text = e.NewValue.ToString("0.0", CultureInfo.InvariantCulture);
        }

        // Shared by sliders whose Tag names their value TextBlock
        private void SliderSeconds_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
        {
            var slider = sender as System.Windows.Controls.Slider;
            if (slider?.Tag is string name && FindName(name) is System.Windows.Controls.TextBlock tb)
                tb.Text = e.NewValue.ToString(slider.Maximum <= 1.0 ? "0.00" : "0.0", CultureInfo.InvariantCulture);
        }

        // ════════════════════════════════════════════════════════════════
        //  CUSTOM CHROME
        // ════════════════════════════════════════════════════════════════

        private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2) ToggleMaximize();
            else DragMove();
        }

        private void BtnClose_Click(object sender, RoutedEventArgs e)    => Close();
        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = System.Windows.WindowState.Minimized;
        private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();

        private void ToggleMaximize()
        {
            WindowState = WindowState == System.Windows.WindowState.Maximized
                ? System.Windows.WindowState.Normal
                : System.Windows.WindowState.Maximized;
            BtnMaximize.Content = WindowState == System.Windows.WindowState.Maximized ? "❐" : "□";
        }

        // ════════════════════════════════════════════════════════════════
        //  CONNECT / DISCONNECT
        // ════════════════════════════════════════════════════════════════

        private void BtnConnect_Click(object sender, RoutedEventArgs e)
        {
            if (GameProcess != null)
            {
                AppendLog("[INFO]: Game is already running, skipping...");
                return;
            }

            string ip   = TxtServerIP.Text.Trim();
            string nick = TxtNickname.Text.Trim();
            if (string.IsNullOrEmpty(ip) || string.IsNullOrEmpty(nick)) return;

            string serverIp   = ip.Contains(":") ? ip.Split(':')[0] : ip;
            string serverPort = ip.Contains(":") ? ip.Split(':')[1] : "25565";

            string rootDir      = AppDomain.CurrentDomain.BaseDirectory;
            string gameDir      = Path.Combine(rootDir, "GameFiles");
            string libDir       = Path.Combine(gameDir, "libraries");
            string verDir       = Path.Combine(gameDir, "versions", "Forge 1.16.5");
            string nativesDir   = Path.Combine(verDir, "natives");
            string forgeJar     = Path.Combine(verDir, "Forge 1.16.5.jar");
            string javaPath     = Path.Combine(rootDir, "java", "bin", "javaw.exe");
            string trackingPath = AgentPath(rootDir);

            var missing = new List<string>();
            if (!Directory.Exists(libDir))    missing.Add(libDir);
            if (!File.Exists(forgeJar))       missing.Add(forgeJar);
            if (!File.Exists(javaPath))       missing.Add(javaPath);
            if (!File.Exists(trackingPath))   missing.Add(trackingPath);
            if (missing.Count > 0)
            {
                foreach (var m in missing) AppendLog("[ERROR]: Missing " + m);
                AppendLog("[ERROR]: Game files not installed — run Setup_GameFiles.ps1 / BUILD_ALL.cmd");
                return;
            }

            var allLibs = Directory.GetFiles(libDir, "*.jar", SearchOption.AllDirectories);
            string cp   = string.Join(";", allLibs) + ";" + forgeJar;

            string javaArgs =
                $"-Xmx{(int)SliderRAM.Value}M " +
                $"-Xms512M " +
                $"-XX:+UseG1GC -XX:+ParallelRefProcEnabled " +
                $"-XX:MaxGCPauseMillis=200 " +
                $"-Djava.library.path=\"{nativesDir}\" " +
                $"-Dminecraft.launcher.brand=minai-launcher " +
                $"-Dminecraft.launcher.version=3.1 " +
                $"--add-exports=java.base/sun.security.util=ALL-UNNAMED " +
                $"--add-exports=jdk.naming.dns/com.sun.jndi.dns=java.naming " +
                $"--add-opens=java.base/java.util.jar=ALL-UNNAMED " +
                $"--add-opens=java.base/java.lang=ALL-UNNAMED " +
                $"-cp \"{cp}\" " +
                $"cpw.mods.modlauncher.Launcher " +
                $"--username {nick} " +
                $"--version \"Forge 1.16.5\" " +
                $"--gameDir \"{gameDir}\" " +
                $"--assetsDir \"{Path.Combine(gameDir, "assets")}\" " +
                $"--assetIndex 1.16 " +
                $"--uuid 0 --accessToken 0 --userType legacy " +
                $"--launchTarget fmlclient " +
                $"--fml.mcVersion 1.16.5 " +
                $"--fml.mcpVersion 20210115.111550 " +
                $"--fml.forgeVersion 36.2.42 " +
                $"--fml.forgeGroup net.minecraftforge " +
                $"--server {serverIp} --port {serverPort}";

            string trackingArgs = BuildTrackingConfig();

            try
            {
                GameProcess = Process.Start(new ProcessStartInfo(javaPath, javaArgs)
                {
                    WorkingDirectory = gameDir,
                });

                TrackingProcess = Process.Start(new ProcessStartInfo(trackingPath)
                {
                    Arguments       = QuoteArg(trackingArgs),   // raw JSON would lose its quotes
                    WindowStyle     = ProcessWindowStyle.Hidden,
                    CreateNoWindow  = true,
                    UseShellExecute = false,
                });

                AppendLog($"[OK]: Game started. Camera: {GetSelectedCameraId()}, Model: {GetModelName()}, Backend: {GetBackendName()}");
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR]: " + ex.Message);
            }
        }

        private void BtnDisconnect_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                GameProcess?.Kill();
                TrackingProcess?.Kill();
                GameProcess     = null;
                TrackingProcess = null;
                AppendLog("[OK]: Game disconnected.");
            }
            catch (Exception ex)
            {
                AppendLog("[ERROR]: Failed to disconnect — " + ex.Message);
            }
        }

        // ════════════════════════════════════════════════════════════════
        //  NAV / HELPERS
        // ════════════════════════════════════════════════════════════════

        private void GoHome(object sender, RoutedEventArgs e)   => MainTabs.SelectedIndex = 0;
        private void GoConfig(object sender, RoutedEventArgs e) => MainTabs.SelectedIndex = 1;
        private void GoAbout(object sender, RoutedEventArgs e)  => MainTabs.SelectedIndex = 2;

        private void AppendLog(string message)
        {
            TerminalLog.Inlines.Add(new System.Windows.Documents.LineBreak());
            TerminalLog.Inlines.Add(new System.Windows.Documents.Run(message));
        }
    }
}
