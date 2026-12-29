using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;

namespace Scout;

/// <summary>Fast, read-only DXGI adapter probe used at startup so Scout knows in ~1 ms
/// whether hardware GPU / NVIDIA adapters exist without spawning a worker or touching WMI.</summary>
internal static class NativeGpuProbe
{
    [ModuleInitializer]
    internal static void RegisterRuntimeProbe() => LlamaPinnedRuntime.LiveNvidiaPresent = HasNvidiaGpu;
    internal sealed record ProbeResult(bool HasHardwareGpu, bool HasNvidiaGpu);

    const long CacheTtlMs = 5_000;
    static readonly object CacheGate = new();
    static ProbeResult? cachedResult;
    static long cachedAtTick;

    internal static ProbeResult Detect()
    {
        long now = Environment.TickCount64;
        var current = cachedResult;
        if (current is not null && now - Volatile.Read(ref cachedAtTick) < CacheTtlMs)
        {
            return current;
        }
        lock (CacheGate)
        {
            now = Environment.TickCount64;
            if (cachedResult is not null && now - cachedAtTick < CacheTtlMs)
            {
                return cachedResult;
            }
            cachedResult = ProbeCore();
            Volatile.Write(ref cachedAtTick, now);
            return cachedResult;
        }
    }
    internal static bool HasHardwareGpu() => Detect().HasHardwareGpu;
    internal static bool HasNvidiaGpu() => Detect().HasNvidiaGpu;

    const uint DxgiAdapterFlagSoftware = 2;
    const uint NvidiaVendorId = 0x10DE;
    static readonly Guid DxgiFactory1Id = new("770aae78-f26f-4dba-a829-253c83d1b387");

    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIFactory1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumAdapters();
        void MakeWindowAssociation();
        void GetWindowAssociation();
        void CreateSwapChain();
        void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint Adapter, out IntPtr ppAdapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDXGIAdapter1
    {
        void SetPrivateData();
        void SetPrivateDataInterface();
        void GetPrivateData();
        void GetParent();
        void EnumOutputs();
        void GetDesc();
        void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 pDesc);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public UIntPtr DedicatedVideoMemory;
        public UIntPtr DedicatedSystemMemory;
        public UIntPtr SharedSystemMemory;
        public long AdapterLuid;
        public uint Flags;
    }

    [DllImport("dxgi.dll")]
    static extern int CreateDXGIFactory1(ref Guid riid, out IDXGIFactory1 ppFactory);

    static ProbeResult ProbeCore()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
            {
                return new(false, false);
            }
            var iid = DxgiFactory1Id;
            if (CreateDXGIFactory1(ref iid, out var factory) != 0 || factory is null)
            {
                return new(false, false);
            }
            try
            {
                bool hardware = false;
                bool nvidia = false;
                for (uint i = 0; factory.EnumAdapters1(i, out var ptr) == 0; i++)
                {
                    if (ptr == IntPtr.Zero) continue;
                    IDXGIAdapter1? adapter = null;
                    try
                    {
                        adapter = (IDXGIAdapter1)Marshal.GetObjectForIUnknown(ptr);
                        Marshal.Release(ptr);
                        ptr = IntPtr.Zero;
                        if (adapter.GetDesc1(out var desc) == 0 && (desc.Flags & DxgiAdapterFlagSoftware) == 0)
                        {
                            hardware = true;
                            if (desc.VendorId == NvidiaVendorId)
                            {
                                nvidia = true;
                            }
                        }
                    }
                    finally
                    {
                        if (ptr != IntPtr.Zero) Marshal.Release(ptr);
                        if (adapter is not null) Marshal.ReleaseComObject(adapter);
                    }
                }
                return new(hardware, nvidia);
            }
            finally
            {
                Marshal.ReleaseComObject(factory);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or COMException or InvalidCastException)
        {
            return new(false, false);
        }
    }
}
