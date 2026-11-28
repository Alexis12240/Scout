using System;
using System.Runtime.InteropServices;

namespace Scout;

/// <summary>Suspend and resume of the system, including Modern Standby. On Modern
/// Standby the Desktop Activity Moderator freezes desktop processes without broadcasting
/// WM_POWERBROADCAST to them (SystemEvents.PowerModeChanged never fired), so a standby
/// was later counted as unobserved time. Processes that register here are notified.</summary>
internal sealed class SuspendResumeNotification : IDisposable
{
    const uint DeviceNotifyCallback = 2, PbtApmSuspend = 4, PbtApmResumeSuspend = 7, PbtApmResumeAutomatic = 18;
    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    delegate uint Callback(IntPtr context, uint type, IntPtr setting);
    [StructLayout(LayoutKind.Sequential)]
    struct SubscribeParameters { public IntPtr Callback; public IntPtr Context; }
    [DllImport("powrprof.dll")]
    static extern uint PowerRegisterSuspendResumeNotification(uint flags, IntPtr recipient, out IntPtr registration);
    [DllImport("powrprof.dll")]
    static extern uint PowerUnregisterSuspendResumeNotification(IntPtr registration);

    readonly Callback callback;
    IntPtr parameters;
    IntPtr registration;

    SuspendResumeNotification(Action<bool> changed)
    {
        // The delegate and the parameter block stay alive until unregistration.
        callback = (_, type, _) => { if (Transition(type) is bool suspended) changed(suspended); return 0; };
        parameters = Marshal.AllocHGlobal(Marshal.SizeOf<SubscribeParameters>());
        Marshal.StructureToPtr(new SubscribeParameters { Callback = Marshal.GetFunctionPointerForDelegate(callback) }, parameters, false);
    }

    /// <summary>true for a suspend, false for a resume (attended or automatic), null otherwise.</summary>
    internal static bool? Transition(uint type) => type switch
    { PbtApmSuspend => true, PbtApmResumeSuspend or PbtApmResumeAutomatic => false, _ => null };

    /// <summary>Registers <paramref name="changed"/> (true on suspend, false on resume), or
    /// returns null when the system refuses the registration.</summary>
    internal static SuspendResumeNotification? Register(Action<bool> changed)
    {
        var notification = new SuspendResumeNotification(changed);
        if (PowerRegisterSuspendResumeNotification(DeviceNotifyCallback, notification.parameters, out notification.registration) == 0)
            return notification;
        notification.Dispose();
        return null;
    }

    public void Dispose()
    {
        if (registration != IntPtr.Zero) { PowerUnregisterSuspendResumeNotification(registration); registration = IntPtr.Zero; }
        if (parameters != IntPtr.Zero) { Marshal.FreeHGlobal(parameters); parameters = IntPtr.Zero; }
        GC.KeepAlive(callback);
    }
}
