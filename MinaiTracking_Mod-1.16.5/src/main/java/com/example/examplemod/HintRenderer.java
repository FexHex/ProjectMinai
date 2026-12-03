package com.example.examplemod;

import com.mojang.blaze3d.matrix.MatrixStack;
import com.mojang.blaze3d.systems.RenderSystem;
import net.minecraft.client.Minecraft;
import net.minecraft.client.gui.AbstractGui;
import net.minecraft.client.gui.FontRenderer;
import net.minecraft.client.resources.I18n;
import net.minecraft.util.ResourceLocation;

/**
 * Frame-by-frame gesture hints.
 *   focused   → list of gestures in the top-left corner, the active one highlighted
 *   unfocused → "soldier pose" hint drawn right over the camera stream (the player)
 *
 * Sprite strips come from tools/gen_hints.py: 64x96 frames laid out horizontally.
 */
public class HintRenderer {

    private static final int FW = 64, FH = 96;

    private static final int ACCENT     = 0x50E6FF;
    private static final float FADE_SPEED = 0.12f;

    private static final class Anim {
        final ResourceLocation tex;
        final int frames, frameMs;

        Anim(String name, int frames, int frameMs) {
            this.tex     = new ResourceLocation("minaitracking_mod", "textures/hints/" + name + ".png");
            this.frames  = frames;
            this.frameMs = frameMs;
        }

        int frame(long now) { return (int) ((now / frameMs) % frames); }
    }

    private static final Anim WALK_FWD   = new Anim("walk_fwd",   4, 260);
    private static final Anim WALK_BACK  = new Anim("walk_back",  4, 260);
    private static final Anim TURN_LEFT  = new Anim("turn_left",  6, 220);
    private static final Anim TURN_RIGHT = new Anim("turn_right", 6, 220);
    private static final Anim TPOSE      = new Anim("tpose",      4, 380);
    private static final Anim HANDS_UP   = new Anim("hands_up",   5, 320);
    private static final Anim SOLDIER    = new Anim("soldier",    4, 420);

    private static final class Row {
        final Anim anim; final String key; final int cmdBit;
        Row(Anim anim, String key, int cmdBit) { this.anim = anim; this.key = key; this.cmdBit = cmdBit; }
    }

    // cmdBit matches SharedMemHandler CMD_*; 0 = highlighted by defocus progress instead
    private static final Row[] ROWS = {
        new Row(WALK_FWD,   "hint.minai.walk_fwd",   0x01),
        new Row(WALK_BACK,  "hint.minai.walk_back",  0x02),
        new Row(TURN_LEFT,  "hint.minai.turn_left",  0x04),
        new Row(TURN_RIGHT, "hint.minai.turn_right", 0x08),
        new Row(TPOSE,      "hint.minai.tpose",      0x10),
        new Row(HANDS_UP,   "hint.minai.hands_up",   0),
    };

    private float focusFade = 0f;
    private float idleFade  = 0f;

    /** sx..sh — current on-screen rect of the camera stream. */
    public void render(MatrixStack ms, boolean locked, int sx, int sy, int sw, int sh) {
        focusFade = approach(focusFade, locked ? 1f : 0f);
        idleFade  = approach(idleFade,  locked ? 0f : 1f);
        long now = System.currentTimeMillis();

        if (focusFade > 0.01f) drawFocusHints(ms, now, focusFade);
        if (idleFade  > 0.01f) drawSoldierHint(ms, now, idleFade, sx, sy, sw, sh);
    }

    // ── focused: top-left gesture list ────────────────────────────────────────

    private void drawFocusHints(MatrixStack ms, long now, float fade) {
        FontRenderer font = Minecraft.getInstance().font;
        int cmd        = ExampleMod.HANDLER.getCommands();
        float defocusProg = ExampleMod.HANDLER.getDefocusProgress();

        final int rowH = 28, spriteW = 16, spriteH = 24, pad = 4;
        int labelW = 0;
        for (Row r : ROWS) labelW = Math.max(labelW, font.width(I18n.get(r.key)));
        int panelW = pad + spriteW + pad + labelW + pad * 2;

        int x0 = 6 - Math.round((1f - fade) * (panelW + 6));   // slide in from the left
        int y  = 6;

        for (Row r : ROWS) {
            boolean active = r.cmdBit != 0 ? (cmd & r.cmdBit) != 0 : defocusProg > 0f;

            AbstractGui.fill(ms, x0, y, x0 + panelW, y + rowH - 2,
                    argb(active ? 0x103850 : 0x000000, (active ? 0.75f : 0.55f) * fade));
            if (active)
                AbstractGui.fill(ms, x0, y, x0 + 2, y + rowH - 2, argb(ACCENT, fade));

            drawFrame(ms, r.anim, now, x0 + pad, y + 1, spriteW, spriteH, fade);

            String label = I18n.get(r.key);
            int tx = x0 + pad + spriteW + pad;
            font.drawShadow(ms, label, tx, y + (rowH - 2 - 8) / 2f,
                    argb(active ? 0xFFFFFF : 0xB0B0B0, fade));

            if (r.cmdBit == 0 && defocusProg > 0f) {
                int bw = labelW;
                AbstractGui.fill(ms, tx, y + rowH - 6, tx + bw, y + rowH - 4, argb(0x303030, fade));
                AbstractGui.fill(ms, tx, y + rowH - 6, tx + Math.round(bw * Math.min(defocusProg, 1f)),
                        y + rowH - 4, argb(ACCENT, fade));
            }
            y += rowH;
        }
    }

    // ── not focused: soldier-pose hint over the player ────────────────────────

    private void drawSoldierHint(MatrixStack ms, long now, float fade, int sx, int sy, int sw, int sh) {
        FontRenderer font = Minecraft.getInstance().font;
        float lockProg = ExampleMod.HANDLER.getLockProgress();

        int spriteH = Math.round(sh * 0.62f);
        int spriteW = spriteH * FW / FH;
        int cx = sx + sw / 2;
        int spriteY = sy + Math.round(sh * 0.06f);

        drawFrame(ms, SOLDIER, now, cx - spriteW / 2, spriteY, spriteW, spriteH, 0.85f * fade);

        // caption strip along the bottom of the stream
        int stripH = 36;
        int stripY = sy + sh - stripH;
        AbstractGui.fill(ms, sx, stripY, sx + sw, sy + sh, argb(0x000000, 0.65f * fade));

        String title = I18n.get(lockProg > 0f ? "hint.minai.soldier_hold" : "hint.minai.soldier");
        font.drawShadow(ms, title, cx - font.width(title) / 2f, stripY + 6, argb(0xFFFFFF, fade));

        int bw = Math.round(sw * 0.6f), bx = cx - bw / 2, by = stripY + 22;
        AbstractGui.fill(ms, bx, by, bx + bw, by + 5, argb(0x303030, fade));
        if (lockProg > 0f) {
            int pulse = (now / 250) % 2 == 0 ? ACCENT : 0x9AF2FF;
            AbstractGui.fill(ms, bx, by, bx + Math.round(bw * Math.min(lockProg, 1f)), by + 5, argb(pulse, fade));
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static void drawFrame(MatrixStack ms, Anim a, long now, int x, int y, int w, int h, float alpha) {
        Minecraft.getInstance().getTextureManager().bind(a.tex);
        RenderSystem.enableBlend();
        RenderSystem.defaultBlendFunc();
        RenderSystem.color4f(1f, 1f, 1f, alpha);
        AbstractGui.blit(ms, x, y, w, h, a.frame(now) * FW, 0, FW, FH, FW * a.frames, FH);
        RenderSystem.color4f(1f, 1f, 1f, 1f);
        RenderSystem.disableBlend();
    }

    /** Font ignores alpha below 4, so keep it above that. */
    private static int argb(int rgb, float alpha) {
        int a = Math.max(5, Math.min(255, Math.round(alpha * 255f)));
        return (a << 24) | (rgb & 0xFFFFFF);
    }

    private static float approach(float v, float target) {
        return v + (target - v) * FADE_SPEED;
    }
}
