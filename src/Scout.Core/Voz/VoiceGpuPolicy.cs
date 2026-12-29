using System;

namespace Scout.Core;

/// <summary>Hardware and power snapshot used by <see cref="VoiceGpuPolicy"/> to choose the
/// execution device and idle retention window for local speech and intent models.</summary>
public sealed record VoiceGpuEnvironment(
    bool OnBattery,
    bool HasDiscreteGpu,
    bool PreferGpu = true,
    long? FreeVramBytes = null,
    long MaxVramBudgetBytes = VoiceGpuPolicy.DefaultMaxVramBudgetBytes,
    long MinRequiredVramBytes = VoiceGpuPolicy.DefaultMinRequiredVramBytes,
    TimeSpan? AcIdleTimeout = null,
    TimeSpan? BatteryIdleTimeout = null);

/// <summary>Resolved execution target for Whisper or the local intent LLM. Never hardcodes
/// a vendor-specific adapter index: GPU selection uses <see cref="AutoDiscreteGpuDevice"/> (-1)
/// so the native runtime picks the discrete GPU and avoids the integrated display adapter.</summary>
public sealed record VoiceGpuDeviceChoice(
    bool UseGpu,
    int GpuDevice,
    TimeSpan IdleTimeout,
    long MaxVramBytes,
    string Reason);

/// <summary>Deterministic GPU, VRAM, battery, and idle-unload policy for voice models.
/// Ensures Stage-1 wake-word listening stays on CPU, Stage-2/LLM models prefer the discrete GPU
/// on AC within a bounded VRAM cap, unload automatically when idle, and fall back cleanly to CPU
/// on battery, without a discrete GPU, or under VRAM pressure.</summary>
public static class VoiceGpuPolicy
{
    /// <summary>Matches <c>DictationOptions.AutoGpuDevice</c> (-1): let the native runtime select
    /// the discrete GPU rather than hardcoding adapter 0 (typically the integrated GPU).</summary>
    public const int AutoDiscreteGpuDevice = -1;

    /// <summary>Default VRAM ceiling (1.5 GiB) reserved for voice + intent models so desktop
    /// animations and compositor surfaces keep headroom on 6 GB laptop GPUs.</summary>
    public const long DefaultMaxVramBudgetBytes = 1536L * 1024 * 1024;

    /// <summary>Minimum free VRAM (512 MiB) required before admitting a GPU voice model.</summary>
    public const long DefaultMinRequiredVramBytes = 512L * 1024 * 1024;

    public static readonly TimeSpan DefaultAcIdleTimeout = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan DefaultBatteryIdleTimeout = TimeSpan.FromSeconds(15);
    public static readonly TimeSpan MinIdleTimeout = TimeSpan.FromSeconds(10);
    public static readonly TimeSpan MaxIdleTimeout = TimeSpan.FromMinutes(5);

    public static VoiceGpuDeviceChoice Resolve(VoiceGpuEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);

        long vramBudget = environment.MaxVramBudgetBytes > 0
            ? environment.MaxVramBudgetBytes
            : DefaultMaxVramBudgetBytes;

        long minVram = environment.MinRequiredVramBytes > 0
            ? environment.MinRequiredVramBytes
            : DefaultMinRequiredVramBytes;

        TimeSpan acIdle = ClampTimeout(environment.AcIdleTimeout ?? DefaultAcIdleTimeout);
        TimeSpan batteryIdle = ClampTimeout(environment.BatteryIdleTimeout ?? DefaultBatteryIdleTimeout);

        if (!environment.PreferGpu)
        {
            return new VoiceGpuDeviceChoice(false, 0, batteryIdle, 0, "user-cpu");
        }

        if (environment.OnBattery)
        {
            return new VoiceGpuDeviceChoice(false, 0, batteryIdle, 0, "battery-cpu");
        }

        if (!environment.HasDiscreteGpu)
        {
            return new VoiceGpuDeviceChoice(false, 0, batteryIdle, 0, "no-discrete-gpu");
        }

        if (environment.FreeVramBytes.HasValue && environment.FreeVramBytes.Value < minVram)
        {
            return new VoiceGpuDeviceChoice(false, 0, batteryIdle, 0, "vram-pressure");
        }

        return new VoiceGpuDeviceChoice(
            UseGpu: true,
            GpuDevice: AutoDiscreteGpuDevice,
            IdleTimeout: acIdle,
            MaxVramBytes: vramBudget,
            Reason: "discrete-gpu-ac");
    }

    static TimeSpan ClampTimeout(TimeSpan timeout)
    {
        if (timeout < MinIdleTimeout) return MinIdleTimeout;
        if (timeout > MaxIdleTimeout) return MaxIdleTimeout;
        return timeout;
    }
}
