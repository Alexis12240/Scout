using System;
using System.Runtime.InteropServices;
using Scout.Core;

namespace Scout;

/// <summary>
/// Captures the UI thread's native module and instruction offset during a detected freeze.
/// Performs zero managed allocations or symbol lookups while the UI thread is suspended,
/// avoiding loader/heap deadlocks, and strips full paths to bare module names afterwards.
/// </summary>
internal static class UiThreadSampler
{
    const uint ThreadSuspendResume = 0x0002;
    const uint ThreadGetContext = 0x0008;
    const uint ContextAmd64Control = 0x00100001;
    const int ContextAmd64Size = 1232;
    const int ContextFlagsOffset = 0x30;
    const int ContextRipOffset = 0xF8;
    const uint GetModuleHandleExFlagFromAddress = 0x00000004;
    const uint GetModuleHandleExFlagUnchangedRefCount = 0x00000002;

    internal static uint CurrentOsThreadId() => GetCurrentThreadId();

    internal static UiStallSample? TrySample(uint osThreadId, long elapsedMs)
    {
        if (osThreadId == 0 || RuntimeInformation.ProcessArchitecture != Architecture.X64)
            return null;

        IntPtr threadHandle = IntPtr.Zero;
        IntPtr rawBuffer = IntPtr.Zero;
        ulong rip = 0;
        bool captured = false;
        try
        {
            threadHandle = OpenThread(ThreadSuspendResume | ThreadGetContext, false, osThreadId);
            if (threadHandle == IntPtr.Zero) return null;

            // Allocate and initialize the 16-byte-aligned CONTEXT buffer before suspending.
            rawBuffer = Marshal.AllocHGlobal(ContextAmd64Size + 16);
            long alignedAddr = (rawBuffer.ToInt64() + 15) & ~15L;
            IntPtr contextPtr = new(alignedAddr);
            unsafe
            {
                new Span<byte>((void*)contextPtr, ContextAmd64Size).Clear();
            }
            Marshal.WriteInt32(contextPtr, ContextFlagsOffset, unchecked((int)ContextAmd64Control));

            uint suspendResult = SuspendThread(threadHandle);
            if (suspendResult == uint.MaxValue) return null;
            try
            {
                if (GetThreadContext(threadHandle, contextPtr))
                {
                    rip = unchecked((ulong)Marshal.ReadInt64(contextPtr, ContextRipOffset));
                    captured = rip != 0;
                }
            }
            finally
            {
                _ = ResumeThread(threadHandle);
            }
        }
        catch
        {
            return null;
        }
        finally
        {
            if (rawBuffer != IntPtr.Zero) Marshal.FreeHGlobal(rawBuffer);
            if (threadHandle != IntPtr.Zero) CloseHandle(threadHandle);
        }

        if (!captured) return null;

        try
        {
            if (GetModuleHandleExW(
                GetModuleHandleExFlagFromAddress | GetModuleHandleExFlagUnchangedRefCount,
                new IntPtr(unchecked((long)rip)),
                out IntPtr moduleHandle) && moduleHandle != IntPtr.Zero)
            {
                char[] nameBuffer = new char[260];
                uint chars = GetModuleFileNameW(moduleHandle, nameBuffer, (uint)nameBuffer.Length);
                string? modulePath = chars > 0 ? new string(nameBuffer, 0, (int)Math.Min(chars, (uint)nameBuffer.Length)) : null;
                ulong moduleBase = unchecked((ulong)moduleHandle.ToInt64());
                ulong offset = rip >= moduleBase ? rip - moduleBase : 0;
                return new UiStallSample(elapsedMs, modulePath, offset);
            }
        }
        catch
        {
            // Fall through to unmapped sample.
        }

        return new UiStallSample(elapsedMs, null, rip & 0xFFFFUL);
    }

    [DllImport("kernel32.dll")]
    static extern uint GetCurrentThreadId();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern IntPtr OpenThread(uint dwDesiredAccess, [MarshalAs(UnmanagedType.Bool)] bool bInheritHandle, uint dwThreadId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint SuspendThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern uint ResumeThread(IntPtr hThread);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetThreadContext(IntPtr hThread, IntPtr lpContext);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetModuleHandleExW(uint dwFlags, IntPtr lpModuleName, out IntPtr phModule);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern uint GetModuleFileNameW(IntPtr hModule, [Out] char[] lpFilename, uint nSize);
}
