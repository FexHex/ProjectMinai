# Builds the tracking agent into DIST_FOLDER:
#   DIST_FOLDER\TrackingAgent\        DirectML build (any DX12 GPU: AMD / NVIDIA / Intel, CPU fallback)
#   DIST_FOLDER\TrackingAgent_CUDA\   CUDA build (NVIDIA, CPU fallback) - needs CUDA 12 + cuDNN 9 DLLs
#   DIST_FOLDER\AgentModel\           YOLO26 pose models (.onnx) shared by both
#
# The .onnx models are exported once with Python + ultralytics (developer machine only).
# CUDA / cuDNN DLLs are taken from -CudaDlls, or from an installed CUDA build of PyTorch.
param(
    [string]$CudaDlls = "",
    [switch]$SkipCuda
)
$ErrorActionPreference = "Stop"
$here = $PSScriptRoot
$dist = Join-Path $here "DIST_FOLDER"
$models = Join-Path $here "AgentModel"

# -- 1. models ---------------------------------------------------------------
$need = "yolo26n-pose.onnx", "yolo26m-pose.onnx", "yolo26x-pose.onnx"
if ($need | Where-Object { -not (Test-Path (Join-Path $models $_)) }) {
    Write-Host "[1/4] Exporting YOLO26 pose models to ONNX (python + ultralytics)..."
    $env:YOLO_AUTOINSTALL = "False"
    python (Join-Path $here "tools\export_models.py") $models
    if ($LASTEXITCODE -ne 0) { throw "model export failed" }
} else { Write-Host "[1/4] Models present." }

if (Test-Path $dist) { Remove-Item $dist -Recurse -Force }
New-Item -ItemType Directory -Path "$dist\AgentModel" | Out-Null
$need | ForEach-Object { Copy-Item (Join-Path $models $_) "$dist\AgentModel\" }

# -- 2. DirectML build -------------------------------------------------------
Write-Host "[2/4] Publishing DirectML agent..."
dotnet publish (Join-Path $here "MinaiAgent.csproj") -c Release -o "$dist\TrackingAgent" -nologo -v q
if ($LASTEXITCODE -ne 0) { throw "DirectML publish failed" }

# -- 3. CUDA build -----------------------------------------------------------
if (-not $SkipCuda) {
    if (-not $CudaDlls) {
        $CudaDlls = python -c "import torch, os; print(os.path.join(os.path.dirname(torch.__file__), 'lib'))" 2>$null
    }
    $cudaList = "cudart64_12.dll", "cublas64_12.dll", "cublasLt64_12.dll", "cufft64_11.dll",
                "cudnn64_9.dll", "cudnn_graph64_9.dll", "cudnn_ops64_9.dll", "cudnn_cnn64_9.dll",
                "cudnn_heuristic64_9.dll", "cudnn_engines_precompiled64_9.dll",
                "cudnn_engines_runtime_compiled64_9.dll", "nvrtc64_120_0.dll", "nvrtc64_120_0.alt.dll",
                "nvrtc-builtins64_126.dll", "nvJitLink_120_0.dll"
    $missing = $cudaList | Where-Object { -not $CudaDlls -or -not (Test-Path (Join-Path $CudaDlls $_)) }
    if ($missing) {
        Write-Host "[3/4] CUDA DLLs not found ($($missing -join ', ')) - skipping the CUDA agent." -ForegroundColor Yellow
    } else {
        Write-Host "[3/4] Publishing CUDA agent..."
        dotnet publish (Join-Path $here "MinaiAgent.csproj") -c Release -p:Accel=Cuda -o "$dist\TrackingAgent_CUDA" -nologo -v q
        if ($LASTEXITCODE -ne 0) { throw "CUDA publish failed" }
        $cudaList | ForEach-Object { Copy-Item (Join-Path $CudaDlls $_) "$dist\TrackingAgent_CUDA\" }
    }
} else { Write-Host "[3/4] CUDA agent skipped." }

# -- 4. trim -----------------------------------------------------------------
Write-Host "[4/4] Trimming..."
Get-ChildItem $dist -Recurse -Include *.pdb, *.lib, DirectML.Debug.dll, onnxruntime_providers_tensorrt.dll |
    Remove-Item -Force
Get-ChildItem $dist -Directory -Recurse -Filter AgentModel |
    Where-Object { $_.Parent.FullName -ne $dist } | Remove-Item -Recurse -Force   # models live in DIST_FOLDER\AgentModel

$mb = [math]::Round((Get-ChildItem $dist -Recurse | Measure-Object Length -Sum).Sum / 1MB)
Write-Host "[OK] Agent built: $dist ($mb MB)" -ForegroundColor Green
