package com.example.examplemod;

import net.minecraft.client.Minecraft;
import net.minecraft.util.text.StringTextComponent;

import java.io.IOException;
import java.io.RandomAccessFile;
import java.nio.ByteOrder;
import java.nio.MappedByteBuffer;
import java.nio.channels.FileChannel;
import java.util.concurrent.atomic.AtomicReference;

/**
 * Reads control state from a memory-mapped file written by the Python agent.
 *
 * File layout (big-endian, matches SharedMemory/Writer.py):
 *   [0]     uint8   write_lock  (1 = Python writing, skip read)
 *   [1]     uint8   state_seq   (increments each write)
 *   [2]     uint8   commands    bitmask: bit0=fwd, bit1=back, bit2=camL, bit3=camR, bit4=rmb
 *   [3]     uint8   flags       bit0=locked, bit1=focused
 *   [4-7]   float   cam_left_speed
 *   [8-11]  float   cam_right_speed
 *   [12-15] uint32  frame_size
 *   [16-19] uint32  frame_seq
 *   [20-23] float   lock_progress  (soldier-pose hold 0..1 while not focused)
 *   [24-27] float   defocus_progress (hands-up hold 0..1 while focused)
 *   [28-63] reserved
 *   [64+]   JPEG bytes
 */
public class SharedMemHandler {

    private static final int SHMEM_SIZE = 64 + 2 * 1024 * 1024;
    private static final int HEADER     = 64;

    private static final int CMD_FWD  = 0x01;
    private static final int CMD_BACK = 0x02;
    private static final int CMD_CAML = 0x04;
    private static final int CMD_CAMR = 0x08;
    private static final int CMD_RMB  = 0x10;

    private static final float CAM_MAX_DEG_PER_TICK = 5.0f;
    private static final float CAM_SMOOTH           = 0.15f;
    private static final float CAM_DEADZONE         = 0.04f;

    // State read from shared memory (updated by background thread)
    private volatile int     commands     = 0;
    private volatile float   camLeftSpeed  = 0f;
    private volatile float   camRightSpeed = 0f;
    private volatile boolean locked       = false;
    private volatile float   lockProgress = 0f;
    private volatile float   defocusProgress = 0f;

    // Camera smoothing (main thread only)
    private float camYawSmooth = 0f;

    // Walk key tracking (main thread only)
    private boolean walkFwdActive  = false;
    private boolean walkBackActive = false;

    // RMB edge detector
    private boolean rmbPrev = false;

    private final AtomicReference<byte[]> latestFrame = new AtomicReference<>(null);
    private volatile boolean running = false;

    private RandomAccessFile raf;
    private MappedByteBuffer buf;

    private final Minecraft mc = Minecraft.getInstance();

    // ── Public API ────────────────────────────────────────────────────────────

    public void start() {
        running = true;
        Thread t = new Thread(this::readerLoop, "MinAI-ShmReader");
        t.setDaemon(true);
        t.start();
    }

    public void stop() {
        running = false;
        stopAllControls();
        closeFile();
    }

    public byte[]  getLatestFrame() { return latestFrame.get(); }
    public boolean isLocked()       { return locked; }
    public int     getCommands()    { return commands; }
    public float   getLockProgress(){ return lockProgress; }
    public float   getDefocusProgress(){ return defocusProgress; }

    // ── Called every Minecraft client tick (main thread) ──────────────────────

    public void applyControls() {
        int     cmd = commands;
        boolean lk  = locked;

        if (!lk || mc.player == null) {
            if (walkFwdActive || walkBackActive) stopAllControls();
            camYawSmooth = 0f;
            return;
        }

        // Walk keys
        boolean wantFwd  = (cmd & CMD_FWD)  != 0;
        boolean wantBack = (cmd & CMD_BACK) != 0;

        if (wantFwd != walkFwdActive) {
            walkFwdActive = wantFwd;
            mc.options.keyUp.setDown(wantFwd);
        }
        if (wantBack != walkBackActive) {
            walkBackActive = wantBack;
            mc.options.keyDown.setDown(wantBack);
        }

        // Camera yaw
        boolean camL = (cmd & CMD_CAML) != 0;
        boolean camR = (cmd & CMD_CAMR) != 0;
        float target = 0f;
        if (camL) target -= camLeftSpeed  * CAM_MAX_DEG_PER_TICK;
        if (camR) target += camRightSpeed * CAM_MAX_DEG_PER_TICK;

        camYawSmooth = camYawSmooth * (1f - CAM_SMOOTH) + target * CAM_SMOOTH;
        float dyaw = clamp(camYawSmooth, -CAM_MAX_DEG_PER_TICK, CAM_MAX_DEG_PER_TICK);
        if (Math.abs(dyaw) >= CAM_DEADZONE) {
            mc.player.yRot  += dyaw;
            mc.player.yRotO  = mc.player.yRot;
        }

        // RMB — fire on rising edge
        boolean rmbNow = (cmd & CMD_RMB) != 0;
        if (rmbNow && !rmbPrev) doRightClick();
        rmbPrev = rmbNow;
    }

    // ── Background reader ─────────────────────────────────────────────────────

    private void readerLoop() {
        String shmPath = System.getenv("TEMP") + "\\minai_shared.bin";

        while (running) {
            try {
                raf = new RandomAccessFile(shmPath, "rw");
                buf = raf.getChannel().map(FileChannel.MapMode.READ_WRITE, 0, SHMEM_SIZE);
                buf.order(ByteOrder.BIG_ENDIAN);
                log("§a[MinAI] Shared memory mapped: " + shmPath);
                readStateLoop();
            } catch (Exception e) {
                if (running) log("§e[MinAI] Waiting for agent: " + e.getMessage());
            } finally {
                closeFile();
                if (locked) {
                    locked = false;
                    mc.execute(this::stopAllControls);
                }
            }
            if (!running) break;
            try { Thread.sleep(2000); } catch (InterruptedException ex) {
                Thread.currentThread().interrupt();
                break;
            }
        }
    }

    private void readStateLoop() throws InterruptedException {
        int lastSeq      = -1;
        int lastFrameSeq = -1;

        while (running) {
            MappedByteBuffer b = buf;
            if (b == null) return;

            // Skip while Python is writing
            if ((b.get(0) & 0xFF) != 0) { Thread.sleep(1); continue; }

            int seq = b.get(1) & 0xFF;
            if (seq == lastSeq) { Thread.sleep(4); continue; }

            int   cmd       = b.get(2)    & 0xFF;
            int   flags     = b.get(3)    & 0xFF;
            float ls        = b.getFloat(4);
            float rs        = b.getFloat(8);
            float lockProg  = b.getFloat(20);
            float defocusProg = b.getFloat(24);
            int   frameSize = b.getInt(12);
            int   frameSeq  = b.getInt(16);

            // Partial-write guard
            if ((b.get(1) & 0xFF) != seq) continue;

            commands      = cmd;
            camLeftSpeed   = ls;
            camRightSpeed  = rs;
            lockProgress   = lockProg;
            defocusProgress = defocusProg;

            boolean newLocked = (flags & 0x01) != 0;
            if (newLocked != locked) {
                locked = newLocked;
                if (!newLocked) {
                    mc.execute(this::stopAllControls);
                    log("§c[MinAI] Unlocked");
                } else {
                    log("§a[MinAI] Locked");
                }
            }

            // Frame (only when sequence changed and size is valid)
            if (frameSeq != lastFrameSeq && frameSize > 0 && frameSize <= SHMEM_SIZE - HEADER) {
                byte[] frame = new byte[frameSize];
                b.position(HEADER);
                b.get(frame, 0, frameSize);
                b.position(0);
                latestFrame.set(frame);
                lastFrameSeq = frameSeq;
            }

            lastSeq = seq;
            Thread.sleep(4);
        }
    }

    // ── Game actions (posted to main thread) ──────────────────────────────────

    private void stopAllControls() {
        walkFwdActive  = false;
        walkBackActive = false;
        camYawSmooth   = 0f;
        mc.execute(() -> {
            mc.options.keyUp.setDown(false);
            mc.options.keyDown.setDown(false);
        });
    }

    private void doRightClick() {
        mc.execute(() -> {
            if (mc.hitResult == null) return;
            if (mc.hitResult.getType() != net.minecraft.util.math.RayTraceResult.Type.BLOCK) return;
            net.minecraft.util.math.BlockRayTraceResult hit =
                (net.minecraft.util.math.BlockRayTraceResult) mc.hitResult;
            net.minecraft.block.Block block =
                mc.level.getBlockState(hit.getBlockPos()).getBlock();
            boolean ok =
                block instanceof net.minecraft.block.DoorBlock         ||
                block instanceof net.minecraft.block.AbstractButtonBlock ||
                block instanceof net.minecraft.block.LeverBlock          ||
                block instanceof net.minecraft.block.TrapDoorBlock;
            if (ok)
                mc.gameMode.useItemOn(mc.player, mc.level,
                    net.minecraft.util.Hand.MAIN_HAND, hit);
        });
    }

    // ── Utilities ─────────────────────────────────────────────────────────────

    private void closeFile() {
        try { if (raf != null) raf.close(); } catch (IOException ignored) {}
        raf = null;
        buf = null;
    }

    private static float clamp(float v, float lo, float hi) {
        return Math.max(lo, Math.min(hi, v));
    }

    private void log(String msg) {
        System.out.println(msg);
        if (mc.player != null)
            mc.execute(() -> mc.player.displayClientMessage(
                new StringTextComponent(msg), false));
    }
}
