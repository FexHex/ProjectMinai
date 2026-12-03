"""
Exports the YOLO26 pose models (lite / full / heavy) to ONNX for the C# agent.

    python tools/export_models.py <output dir>

Needs: pip install ultralytics onnx onnxslim   (developer machine only — the agent itself is Python-free)
"""
import os
import shutil
import sys

os.environ.setdefault("YOLO_AUTOINSTALL", "False")
from ultralytics import YOLO  # noqa: E402

out = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else "AgentModel")
os.makedirs(out, exist_ok=True)
for name in ("yolo26n-pose", "yolo26m-pose", "yolo26x-pose"):
    target = os.path.join(out, name + ".onnx")
    if os.path.exists(target):
        continue
    pt = os.path.join(out, name + ".pt")
    onnx = YOLO(pt).export(format="onnx", dynamic=True, simplify=True, opset=17)   # downloads the .pt if needed
    if os.path.abspath(onnx) != target:
        shutil.move(onnx, target)
    print("exported", target)
