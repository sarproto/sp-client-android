package com.adguard.trusttunnel;

import android.os.ParcelFileDescriptor;
import java.util.List;

/**
 * Minimal Java binding for the official TrustTunnel native Android engine
 * (libtrusttunnel_android.so). The JNI symbol contract is identical to the
 * official com.adguard.trusttunnel.VpnClient wrapper, but this class has no
 * Kotlin/AndroidX runtime dependencies.
 */
public final class VpnClient {
    static {
        System.loadLibrary("trusttunnel_android");
    }

    public interface Listener {
        boolean protectSocket(int socket);
        boolean verifyCertificate(byte[] certificate, List<byte[]> chain);
        void onStateChanged(int state);
        void onConnectionInfo(String info);
    }

    private final String config;
    private final Listener listener;
    private long nativePtr;

    public VpnClient(String config, Listener listener) {
        this.config = config;
        this.listener = listener;
    }

    public synchronized boolean start(ParcelFileDescriptor tun, boolean fallIntoRecovery) {
        nativePtr = createNative(config);
        if (nativePtr == 0) {
            return false;
        }
        int fd = tun != null ? tun.detachFd() : -1;
        boolean ok = startNative(nativePtr, fd, fallIntoRecovery);
        if (!ok) {
            destroyNative(nativePtr);
            nativePtr = 0;
        }
        return ok;
    }

    public synchronized void stop() {
        if (nativePtr != 0) {
            stopNative(nativePtr);
        }
    }

    public synchronized void notifyNetworkChange(boolean available) {
        if (nativePtr != 0) {
            notifyNetworkChangeNative(nativePtr, available);
        }
    }

    public synchronized void close() {
        if (nativePtr != 0) {
            destroyNative(nativePtr);
            nativePtr = 0;
        }
    }

    /** Subtract excluded CIDR routes from the included route list. */
    public static native String[] excludeCidr(String[] includedRoutes, String[] excludedRoutes);

    private native long createNative(String config);
    private native boolean startNative(long nativePtr, int tunFd, boolean fallIntoRecovery);
    private native void stopNative(long nativePtr);
    private native void notifyNetworkChangeNative(long nativePtr, boolean available);
    private native void destroyNative(long nativePtr);

    // Callbacks invoked by native code. Signatures are part of the JNI contract.
    public boolean protectSocket(int socket) {
        return listener != null && listener.protectSocket(socket);
    }

    public boolean verifyCertificate(byte[] certificate, List<byte[]> chain) {
        return listener != null && listener.verifyCertificate(certificate, chain);
    }

    public void onStateChanged(int state) {
        if (listener != null) {
            listener.onStateChanged(state);
        }
    }

    public void onConnectionInfo(String info) {
        if (listener != null) {
            listener.onConnectionInfo(info);
        }
    }
}
