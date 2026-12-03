"""
Generates frame-by-frame hint animations (horizontal sprite strips) for the HUD.

    python tools/gen_hints.py

Output: src/main/resources/assets/minaitracking_mod/textures/hints/<name>.png
Each strip is FRAMES * 64 px wide, 96 px tall. The figure is drawn as the
player sees themself in the mirrored camera: its screen-left arm turns left.
Frame counts must match HintRenderer.java.
"""
import math
import os
from PIL import Image, ImageDraw

FW, FH = 64, 96
SS = 4                                   # supersampling for smooth lines
OUT = os.path.join(os.path.dirname(__file__), "..", "src", "main", "resources",
                   "assets", "minaitracking_mod", "textures", "hints")

WHITE  = (240, 240, 240, 255)
ACCENT = (80, 230, 255, 255)
OUTLN  = (0, 0, 0, 200)

HEAD, NECK = (32, 13), (32, 22)
SHO_L, SHO_R = (23, 26), (41, 26)
HIP_L, HIP_R = (27, 52), (37, 52)
ARM = 21                                  # shoulder → wrist, straight


def arm_straight(sho, ang_deg, side):
    """ang 0 = hanging down, 90 = horizontal, 180 = up. side -1 = screen-left."""
    a = math.radians(ang_deg)
    dx, dy = side * math.sin(a), math.cos(a)
    elb = (sho[0] + dx * ARM * 0.52, sho[1] + dy * ARM * 0.52)
    wri = (sho[0] + dx * ARM, sho[1] + dy * ARM)
    return elb, wri


def leg(hip, lift):
    """lift 0 = standing, 1 = knee high: knee swings out and up, foot leaves the ground."""
    side = -1 if hip[0] < 32 else 1
    stand_k = (hip[0] + side * 1, hip[1] + 18)
    stand_a = (hip[0] + side * 1, hip[1] + 36)
    up_k = (hip[0] + side * 9, hip[1] + 6)
    up_a = (hip[0] + side * 5, hip[1] + 21)
    mix = lambda a, b: (a[0] + (b[0] - a[0]) * lift, a[1] + (b[1] - a[1]) * lift)
    return mix(stand_k, up_k), mix(stand_a, up_a)


def pose(l_arm, r_arm, l_lift=0.0, r_lift=0.0, accent=()):
    """l_arm / r_arm: (elbow, wrist) for screen-left / screen-right arm."""
    lk, la = leg(HIP_L, l_lift)
    rk, ra = leg(HIP_R, r_lift)
    return {
        "segs": [
            ("torso", NECK, ((HIP_L[0] + HIP_R[0]) / 2, HIP_L[1])),
            ("sho", SHO_L, SHO_R), ("hip", HIP_L, HIP_R),
            ("larm", SHO_L, l_arm[0]), ("larm", l_arm[0], l_arm[1]),
            ("rarm", SHO_R, r_arm[0]), ("rarm", r_arm[0], r_arm[1]),
            ("lleg", HIP_L, lk), ("lleg", lk, la),
            ("rleg", HIP_R, rk), ("rleg", rk, ra),
        ],
        "accent": set(accent),
        "feet": (la, ra),
    }


def render(frames):
    strip = Image.new("RGBA", (FW * len(frames), FH), (0, 0, 0, 0))
    for i, fr in enumerate(frames):
        big = Image.new("RGBA", (FW * SS, FH * SS), (0, 0, 0, 0))
        d = ImageDraw.Draw(big)
        s = lambda p: (p[0] * SS, p[1] * SS)
        # ground shadow
        d.ellipse([s((16, 89)), s((48, 94))], fill=(0, 0, 0, 90))
        for width, colour_of in ((7, lambda n: OUTLN), (4, lambda n: ACCENT if n in fr["accent"] else WHITE)):
            for name, a, b in fr["segs"]:
                d.line([s(a), s(b)], fill=colour_of(name), width=width * SS)
                for p in (a, b):
                    r = width * SS / 2
                    d.ellipse([p[0] * SS - r, p[1] * SS - r, p[0] * SS + r, p[1] * SS + r],
                              fill=colour_of(name))
            hr = 7 * SS + (width - 4) * SS / 2
            d.ellipse([HEAD[0] * SS - hr, HEAD[1] * SS - hr, HEAD[0] * SS + hr, HEAD[1] * SS + hr],
                      fill=colour_of("head"))
        strip.alpha_composite(big.resize((FW, FH), Image.LANCZOS), (i * FW, 0))
    return strip


DOWN_L = arm_straight(SHO_L, 6, -1)
DOWN_R = arm_straight(SHO_R, 6, +1)
CHEST_L = ((17, 40), (27, 33))           # elbows bent, hands at the chest
CHEST_R = ((47, 40), (37, 33))

ANIMS = {
    # march in place, arms down → forward
    "walk_fwd": [pose(DOWN_L, DOWN_R, l_lift=1.0, accent=["lleg"]),
                 pose(DOWN_L, DOWN_R),
                 pose(DOWN_L, DOWN_R, r_lift=1.0, accent=["rleg"]),
                 pose(DOWN_L, DOWN_R)],
    # march in place, hands at the chest → backward
    "walk_back": [pose(CHEST_L, CHEST_R, l_lift=1.0, accent=["lleg", "larm", "rarm"]),
                  pose(CHEST_L, CHEST_R, accent=["larm", "rarm"]),
                  pose(CHEST_L, CHEST_R, r_lift=1.0, accent=["rleg", "larm", "rarm"]),
                  pose(CHEST_L, CHEST_R, accent=["larm", "rarm"])],
    # raise one arm sideways — the higher, the faster the turn
    "turn_left":  [pose(arm_straight(SHO_L, a, -1), DOWN_R, accent=["larm"]) for a in (10, 45, 90, 130, 90, 45)],
    "turn_right": [pose(DOWN_L, arm_straight(SHO_R, a, +1), accent=["rarm"]) for a in (10, 45, 90, 130, 90, 45)],
    # T-pose → use (doors, buttons, levers)
    "tpose": [pose(DOWN_L, DOWN_R),
              pose(arm_straight(SHO_L, 50, -1), arm_straight(SHO_R, 50, +1), accent=["larm", "rarm"]),
              pose(arm_straight(SHO_L, 90, -1), arm_straight(SHO_R, 90, +1), accent=["larm", "rarm"]),
              pose(arm_straight(SHO_L, 90, -1), arm_straight(SHO_R, 90, +1), accent=["larm", "rarm"])],
    # both hands up above the head (raised in front, not through a T-pose) → release focus
    "hands_up": [pose(DOWN_L, DOWN_R),
                 pose(((19, 40), (23, 30)), ((45, 40), (41, 30)), accent=["larm", "rarm"]),
                 pose(((19, 25), (21, 11)), ((45, 25), (43, 11)), accent=["larm", "rarm"]),
                 pose(((19, 16), (16, 3)), ((45, 16), (48, 3)), accent=["larm", "rarm"]),
                 pose(((19, 16), (16, 3)), ((45, 16), (48, 3)), accent=["larm", "rarm", "torso"])],
    # soldier pose → take focus
    "soldier": [pose(arm_straight(SHO_L, 35, -1), arm_straight(SHO_R, 35, +1)),
                pose(arm_straight(SHO_L, 18, -1), arm_straight(SHO_R, 18, +1)),
                pose(arm_straight(SHO_L, 4, -1), arm_straight(SHO_R, 4, +1), accent=["larm", "rarm"]),
                pose(arm_straight(SHO_L, 4, -1), arm_straight(SHO_R, 4, +1), accent=["larm", "rarm", "torso"])],
}

if __name__ == "__main__":
    os.makedirs(OUT, exist_ok=True)
    for name, frames in ANIMS.items():
        render(frames).save(os.path.join(OUT, f"{name}.png"))
        print(f"{name}: {len(frames)} frames")
