package org.saturn.core;

/**
 * Native JNI bridge to SATURN v1.0 Rust core (`libsaturn_android.so`).
 */
public final class SaturnClient implements AutoCloseable {
    public static final int STATE_DISCONNECTED = 0;
    public static final int STATE_CONNECTING = 1;
    public static final int STATE_CONNECTED = 2;
    public static final int STATE_RECONNECTING = 3;
    public static final int STATE_FAILED = 4;

    static {
        System.loadLibrary("saturn_android");
    }

    public interface Listener {
        boolean protectSocket(int fd);
        void onStateChanged(int state, String detail);
    }

    private long nativeHandle;

    public SaturnClient(String configJson, Listener listener) {
        this.nativeHandle = createNative(configJson, listener);
        if (this.nativeHandle == 0) {
            throw new IllegalStateException("Failed to initialize native Saturn client");
        }
    }

    public boolean start(int tunFd) {
        return nativeHandle != 0 && startNative(nativeHandle, tunFd);
    }

    public void stop() {
        if (nativeHandle != 0) stopNative(nativeHandle);
    }

    public void notifyNetworkChange(boolean available) {
        if (nativeHandle != 0) notifyNetworkChangeNative(nativeHandle, available);
    }

    /** Returns [bytesUp, bytesDown, activeStreams, rttMs, state, transport]. */
    public long[] getStats() {
        if (nativeHandle == 0) return new long[6];
        long[] stats = getStatsNative(nativeHandle);
        return stats != null && stats.length >= 6 ? stats : new long[6];
    }

    public static native String excludeCidrJson(String includedJson, String excludedJson);

    @Override
    public void close() {
        if (nativeHandle != 0) {
            long h = nativeHandle;
            nativeHandle = 0;
            destroyNative(h);
        }
    }

    private native long createNative(String configJson, Listener listener);
    private native boolean startNative(long handle, int tunFd);
    private native void stopNative(long handle);
    private native void notifyNetworkChangeNative(long handle, boolean available);
    private native long[] getStatsNative(long handle);
    private native void destroyNative(long handle);
}
