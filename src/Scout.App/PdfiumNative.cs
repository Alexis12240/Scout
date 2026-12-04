using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace Scout;

/// <summary>Optional in-memory PDFium P/Invoke renderer loaded strictly from
/// <c>AppContext.BaseDirectory\runtime\pdfium.dll</c> with SHA-256 verification
/// when a manifest or configured hash is present, or verified local portable path.</summary>
internal static class PdfiumNative
{
    const int FpdfBitmapBgra = 4;
    const int FpdfAnnotFlag = 0x01;
    const long MaxPdfBytes = 256L * 1024 * 1024;
    const int MaxManifestBytes = 32768;

    static readonly object initLock = new();
    static readonly object renderLock = new();
    static bool initialized;
    static bool? available;
    static IntPtr libraryHandle;

    static InitLibraryFn? initLibrary;
    static LoadMemDocumentFn? loadMemDocument;
    static CloseDocumentFn? closeDocument;
    static GetPageCountFn? getPageCount;
    static LoadPageFn? loadPage;
    static ClosePageFn? closePage;
    static GetPageDimensionFn? getPageWidth;
    static GetPageDimensionFn? getPageHeight;
    static BitmapCreateExFn? bitmapCreateEx;
    static BitmapFillRectFn? bitmapFillRect;
    static RenderPageBitmapFn? renderPageBitmap;
    static BitmapDestroyFn? bitmapDestroy;

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void InitLibraryFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr LoadMemDocumentFn(IntPtr dataBuf, int size, IntPtr password);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void CloseDocumentFn(IntPtr document);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int GetPageCountFn(IntPtr document);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr LoadPageFn(IntPtr document, int pageIndex);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void ClosePageFn(IntPtr page);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate double GetPageDimensionFn(IntPtr page);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate IntPtr BitmapCreateExFn(int width, int height, int format, IntPtr firstScan, int stride);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void BitmapFillRectFn(IntPtr bitmap, int left, int top, int width, int height, uint color);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void RenderPageBitmapFn(IntPtr bitmap, IntPtr page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate void BitmapDestroyFn(IntPtr bitmap);

    sealed record PdfiumManifest(int SchemaVersion, string? Sha256);

    [ModuleInitializer]
    internal static void RegisterMediaVisualRenderer()
    {
        MediaVisualWorker.PdfiumRenderer = TryRenderPage;
        MediaContentReader.PdfiumRenderer = TryRenderPage;
    }

    internal static string DefaultDllPath => Path.Combine(AppContext.BaseDirectory, "runtime", "pdfium.dll");

    internal static void ResetProbe()
    {
        lock (initLock)
        {
            if (libraryHandle == IntPtr.Zero)
            {
                available = null;
            }
        }
    }

    static IEnumerable<string> CandidateDllPaths()
    {
        yield return Path.GetFullPath(DefaultDllPath);
        string? extraDir = Environment.GetEnvironmentVariable("SCOUT_PDFIUM_DIR");
        if (!string.IsNullOrWhiteSpace(extraDir) && Path.IsPathFullyQualified(extraDir))
        {
            yield return Path.Combine(Path.GetFullPath(extraDir), "pdfium.dll");
        }
    }

    internal static bool IsAvailable => EnsureLoaded() && libraryHandle != IntPtr.Zero;

    internal static bool TryVerifyDll(string dllPath, string? expectedSha256)
    {
        if (string.IsNullOrWhiteSpace(dllPath) || !Path.IsPathFullyQualified(dllPath))
        {
            return false;
        }

        string fullPath = Path.GetFullPath(dllPath);
        string? runtimeDir = Path.GetDirectoryName(fullPath);
        if (string.IsNullOrEmpty(runtimeDir) || !Directory.Exists(runtimeDir) || !File.Exists(fullPath))
        {
            return false;
        }

        try
        {
            if ((File.GetAttributes(runtimeDir) & FileAttributes.ReparsePoint) != 0
                || (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        string? configuredHash = expectedSha256 ?? ResolveConfiguredSha256(runtimeDir);
        if (configuredHash is null)
        {
            return false;
        }

        if (configuredHash.Length == 0)
        {
            // Portable mode without a pinned hash manifest: allow only inside runtime\pdfium.dll.
            return string.Equals(fullPath, Path.GetFullPath(DefaultDllPath), StringComparison.OrdinalIgnoreCase);
        }

        if (configuredHash.Length != 64 || !configuredHash.All(Uri.IsHexDigit))
        {
            return false;
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
            byte[] actual = SHA256.HashData(stream);
            return CryptographicOperations.FixedTimeEquals(actual, Convert.FromHexString(configuredHash));
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
    }

    static string? ResolveConfiguredSha256(string runtimeDir)
    {
        string? envHash = Environment.GetEnvironmentVariable("SCOUT_PDFIUM_SHA256");
        if (!string.IsNullOrWhiteSpace(envHash))
        {
            return envHash.Trim();
        }

        string manifestPath = Path.Combine(runtimeDir, "pdfium-manifest.json");
        if (File.Exists(manifestPath))
        {
            try
            {
                if ((File.GetAttributes(manifestPath) & FileAttributes.ReparsePoint) != 0)
                {
                    return null;
                }
                var info = new FileInfo(manifestPath);
                if (info.Length > MaxManifestBytes)
                {
                    return null;
                }
                var manifest = JsonSerializer.Deserialize<PdfiumManifest>(File.ReadAllBytes(manifestPath), new JsonSerializerOptions { MaxDepth = 8 });
                if (manifest is null || manifest.SchemaVersion != 1 || string.IsNullOrWhiteSpace(manifest.Sha256))
                {
                    return null;
                }
                return manifest.Sha256.Trim();
            }
            catch
            {
                return null;
            }
        }

        string shaFile = Path.Combine(runtimeDir, "pdfium.sha256");
        if (File.Exists(shaFile))
        {
            try
            {
                if ((File.GetAttributes(shaFile) & FileAttributes.ReparsePoint) != 0)
                {
                    return null;
                }
                string text = File.ReadAllText(shaFile).Trim();
                int space = text.IndexOf(' ');
                return space > 0 ? text[..space].Trim() : text;
            }
            catch
            {
                return null;
            }
        }

        // Empty string signals portable mode (no hash configured).
        return string.Empty;
    }

    static bool EnsureLoaded()
    {
        if (available is bool cached)
        {
            return cached;
        }

        lock (initLock)
        {
            if (available is bool rechecked)
            {
                return rechecked;
            }

            if (!OperatingSystem.IsWindows() || !Environment.Is64BitProcess)
            {
                available = false;
                return false;
            }

            string? dllPath = CandidateDllPaths().FirstOrDefault(p => TryVerifyDll(p, expectedSha256: null));
            if (dllPath is null)
            {
                available = false;
                return false;
            }

            if (!NativeLibrary.TryLoad(dllPath, out IntPtr handle))
            {
                available = false;
                return false;
            }

            try
            {
                initLibrary = GetExport<InitLibraryFn>(handle, "FPDF_InitLibrary");
                loadMemDocument = GetExport<LoadMemDocumentFn>(handle, "FPDF_LoadMemDocument");
                closeDocument = GetExport<CloseDocumentFn>(handle, "FPDF_CloseDocument");
                getPageCount = GetExport<GetPageCountFn>(handle, "FPDF_GetPageCount");
                loadPage = GetExport<LoadPageFn>(handle, "FPDF_LoadPage");
                closePage = GetExport<ClosePageFn>(handle, "FPDF_ClosePage");
                getPageWidth = GetExport<GetPageDimensionFn>(handle, "FPDF_GetPageWidth");
                getPageHeight = GetExport<GetPageDimensionFn>(handle, "FPDF_GetPageHeight");
                bitmapCreateEx = GetExport<BitmapCreateExFn>(handle, "FPDFBitmap_CreateEx");
                bitmapFillRect = GetExport<BitmapFillRectFn>(handle, "FPDFBitmap_FillRect");
                renderPageBitmap = GetExport<RenderPageBitmapFn>(handle, "FPDF_RenderPageBitmap");
                bitmapDestroy = GetExport<BitmapDestroyFn>(handle, "FPDFBitmap_Destroy");

                lock (renderLock)
                {
                    if (!initialized)
                    {
                        initLibrary();
                        initialized = true;
                    }
                }

                libraryHandle = handle;
                available = true;
                return true;
            }
            catch
            {
                NativeLibrary.Free(handle);
                available = false;
                return false;
            }
        }
    }

    static TDelegate GetExport<TDelegate>(IntPtr handle, string name) where TDelegate : Delegate
    {
        IntPtr export = NativeLibrary.GetExport(handle, name);
        return Marshal.GetDelegateForFunctionPointer<TDelegate>(export);
    }

    internal static bool TryRenderPage(
        string path,
        int pageIndex,
        int maxPixels,
        int? previewWidth,
        out int totalPages,
        out int width,
        out int height,
        out byte[] bgraPixels)
    {
        totalPages = 0;
        width = 0;
        height = 0;
        bgraPixels = Array.Empty<byte>();

        if (!EnsureLoaded() || string.IsNullOrWhiteSpace(path) || pageIndex < 0 || maxPixels < 1024)
        {
            return false;
        }

        byte[] pdfBytes;
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0 || info.Length > MaxPdfBytes)
            {
                return false;
            }
            pdfBytes = File.ReadAllBytes(path);
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }

        lock (renderLock)
        {
            GCHandle pdfHandle = default;
            GCHandle pixelHandle = default;
            IntPtr doc = IntPtr.Zero;
            IntPtr page = IntPtr.Zero;
            IntPtr bitmap = IntPtr.Zero;
            try
            {
                pdfHandle = GCHandle.Alloc(pdfBytes, GCHandleType.Pinned);
                doc = loadMemDocument!(pdfHandle.AddrOfPinnedObject(), pdfBytes.Length, IntPtr.Zero);
                if (doc == IntPtr.Zero)
                {
                    return false;
                }

                totalPages = getPageCount!(doc);
                if (totalPages < 1 || pageIndex >= totalPages)
                {
                    return false;
                }

                page = loadPage!(doc, pageIndex);
                if (page == IntPtr.Zero)
                {
                    return false;
                }

                double pageW = getPageWidth!(page);
                double pageH = getPageHeight!(page);
                if (!double.IsFinite(pageW) || !double.IsFinite(pageH) || pageW <= 0 || pageH <= 0)
                {
                    return false;
                }

                double scale = Math.Min(
                    previewWidth is int pw ? pw / Math.Max(1.0, pageW) : 1280.0 / Math.Max(pageW, pageH),
                    Math.Sqrt(maxPixels / (pageW * pageH)));
                if (!double.IsFinite(scale) || scale <= 0)
                {
                    return false;
                }

                width = Math.Max(1, (int)(pageW * scale));
                height = Math.Max(1, (int)(pageH * scale));
                if ((long)width * height > maxPixels || width > 16384 || height > 16384)
                {
                    return false;
                }

                int stride = checked(width * 4);
                bgraPixels = new byte[checked(stride * height)];
                pixelHandle = GCHandle.Alloc(bgraPixels, GCHandleType.Pinned);
                bitmap = bitmapCreateEx!(width, height, FpdfBitmapBgra, pixelHandle.AddrOfPinnedObject(), stride);
                if (bitmap == IntPtr.Zero)
                {
                    bgraPixels = Array.Empty<byte>();
                    return false;
                }

                bitmapFillRect!(bitmap, 0, 0, width, height, 0xFFFFFFFFu);
                renderPageBitmap!(bitmap, page, 0, 0, width, height, 0, FpdfAnnotFlag);
                return true;
            }
            catch
            {
                bgraPixels = Array.Empty<byte>();
                return false;
            }
            finally
            {
                if (bitmap != IntPtr.Zero) bitmapDestroy!(bitmap);
                if (page != IntPtr.Zero) closePage!(page);
                if (doc != IntPtr.Zero) closeDocument!(doc);
                if (pixelHandle.IsAllocated) pixelHandle.Free();
                if (pdfHandle.IsAllocated) pdfHandle.Free();
            }
        }
    }
}
