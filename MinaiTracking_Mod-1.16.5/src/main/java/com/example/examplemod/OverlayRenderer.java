package com.example.examplemod;

import com.mojang.blaze3d.matrix.MatrixStack;
import com.mojang.blaze3d.systems.RenderSystem;
import net.minecraft.client.Minecraft;
import net.minecraft.client.renderer.texture.DynamicTexture;
import net.minecraft.client.renderer.texture.NativeImage;
import net.minecraft.util.ResourceLocation;
import net.minecraftforge.client.event.RenderGameOverlayEvent;
import net.minecraftforge.eventbus.api.SubscribeEvent;

import javax.imageio.ImageIO;
import java.awt.image.BufferedImage;
import java.io.ByteArrayInputStream;

public class OverlayRenderer {

    private static final ResourceLocation TEXTURE_ID = new ResourceLocation("minaitracking_mod", "stream");

    // Animation speed (0..1 lerp per frame). Higher = faster slide.
    private static final float ANIM_SPEED = 0.08f;

    // Corner size as fraction of screen
    private static final float CORNER_W_FRAC  = 0.27f;
    // Center size as fraction of screen
    private static final float CENTER_W_FRAC  = 0.62f;

    private final HintRenderer hints = new HintRenderer();

    private DynamicTexture dynamicTexture = null;
    private int lastWidth = -1, lastHeight = -1;

    // Animated current rect (all in gui-scaled pixels)
    private float animX, animY, animW, animH;
    private boolean animInit = false;

    @SubscribeEvent
    public void onRenderOverlay(RenderGameOverlayEvent.Post event) {
        if (event.getType() != RenderGameOverlayEvent.ElementType.ALL) return;

        byte[] jpegData = ExampleMod.HANDLER.getLatestFrame();
        if (jpegData == null || jpegData.length == 0) return;

        ResourceLocation loc = uploadJpeg(jpegData);
        if (loc == null) return;

        Minecraft mc  = Minecraft.getInstance();
        int screenW   = mc.getWindow().getGuiScaledWidth();
        int screenH   = mc.getWindow().getGuiScaledHeight();
        boolean locked = ExampleMod.HANDLER.isLocked();

        // Compute target rect
        float tW, tH, tX, tY;
        if (locked) {
            // Corner: top-right, small
            tW = screenW * CORNER_W_FRAC;
            tH = (lastWidth > 0 && lastHeight > 0)
                    ? tW * (lastHeight / (float) lastWidth)
                    : screenH * 0.15f;
            tX = screenW - tW - 12;
            tY = 12;
        } else {
            // Center: large
            tW = screenW * CENTER_W_FRAC;
            tH = (lastWidth > 0 && lastHeight > 0)
                    ? tW * (lastHeight / (float) lastWidth)
                    : screenH * CENTER_W_FRAC;
            tX = (screenW - tW) / 2f;
            tY = (screenH - tH) / 2f;
        }

        // Init on first frame
        if (!animInit) {
            animX = tX; animY = tY; animW = tW; animH = tH;
            animInit = true;
        }

        // Lerp toward target
        animX = lerp(animX, tX, ANIM_SPEED);
        animY = lerp(animY, tY, ANIM_SPEED);
        animW = lerp(animW, tW, ANIM_SPEED);
        animH = lerp(animH, tH, ANIM_SPEED);

        MatrixStack ms = event.getMatrixStack();
        int ix = Math.round(animX), iy = Math.round(animY);
        int iw = Math.round(animW), ih = Math.round(animH);

        // Dark background behind the stream
        net.minecraft.client.gui.AbstractGui.fill(ms, ix - 4, iy - 4, ix + iw + 4, iy + ih + 4, 0xCC000000);

        drawTexturedRect(ms, loc, ix, iy, iw, ih, 255);

        hints.render(ms, locked, ix, iy, iw, ih);
    }

    private ResourceLocation uploadJpeg(byte[] jpegData) {
        try {
            BufferedImage bi = ImageIO.read(new ByteArrayInputStream(jpegData));
            if (bi == null) return null;

            int w = bi.getWidth();
            int h = bi.getHeight();
            NativeImage ni = bufferedImageToNativeImage(bi);

            if (dynamicTexture == null || w != lastWidth || h != lastHeight) {
                if (dynamicTexture != null) {
                    Minecraft.getInstance().getTextureManager().release(TEXTURE_ID);
                    dynamicTexture.close();
                }
                dynamicTexture = new DynamicTexture(ni);
                Minecraft.getInstance().getTextureManager().register(TEXTURE_ID, dynamicTexture);
                lastWidth  = w;
                lastHeight = h;
            } else {
                dynamicTexture.setPixels(ni);
                dynamicTexture.upload();
            }

            return TEXTURE_ID;
        } catch (Exception e) {
            System.err.println("[Overlay] Error: " + e.getMessage());
            return null;
        }
    }

    private NativeImage bufferedImageToNativeImage(BufferedImage bi) {
        int w = bi.getWidth();
        int h = bi.getHeight();
        NativeImage ni = new NativeImage(w, h, false);
        int[] pixels = bi.getRGB(0, 0, w, h, null, 0, w);
        for (int i = 0; i < pixels.length; i++) {
            int argb = pixels[i];
            int a = (argb >> 24) & 0xFF;
            int r = (argb >> 16) & 0xFF;
            int g = (argb >>  8) & 0xFF;
            int b =  argb        & 0xFF;
            ni.setPixelRGBA(i % w, i / w, (a << 24) | (b << 16) | (g << 8) | r);
        }
        return ni;
    }

    private void drawTexturedRect(MatrixStack ms, ResourceLocation loc, int x, int y, int w, int h, int alpha) {
        Minecraft.getInstance().getTextureManager().bind(loc);
        RenderSystem.enableBlend();
        RenderSystem.defaultBlendFunc();
        RenderSystem.color4f(1.0f, 1.0f, 1.0f, alpha / 255f);
        net.minecraft.client.gui.AbstractGui.blit(ms, x, y, 0, 0, w, h, w, h);
        RenderSystem.disableBlend();
    }

    private static float lerp(float a, float b, float t) {
        return a + (b - a) * t;
    }
}
