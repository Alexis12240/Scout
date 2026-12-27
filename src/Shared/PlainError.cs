#nullable enable
using System;
using System.IO;
using System.Net.Http;
using System.Security;
using Scout.Core;
namespace Scout;

/// <summary>Says why something failed in words anyone understands. Windows and .NET explain themselves in codes and in English.</summary>
internal static class PlainError
{
    const int SharingViolation=unchecked((int)0x80070020),LockViolation=unchecked((int)0x80070021);
    const int DiskFull=unchecked((int)0x80070070),HandleDiskFull=unchecked((int)0x80070027);
    const int NoAssociation=1155,FileMissing=2,PathMissing=3,AccessDenied=5,Cancelled=1223;

    /// <summary>The reason, or null when Scout itself wrote the message and it already reads well.</summary>
    internal static UiString? Reason(Exception error)=>error switch
    {
        AggregateException {InnerException:{} inner}=>Reason(inner),
        System.ComponentModel.Win32Exception {NativeErrorCode:FileMissing or PathMissing}=>UiStrings.ErrorMissing,
        System.ComponentModel.Win32Exception {NativeErrorCode:AccessDenied}=>UiStrings.ErrorNoPermission,
        System.ComponentModel.Win32Exception {NativeErrorCode:NoAssociation}=>UiStrings.ErrorNoApp,
        System.ComponentModel.Win32Exception {NativeErrorCode:Cancelled}=>UiStrings.ErrorCancelled,
        _ when error.HResult is SharingViolation or LockViolation=>UiStrings.ErrorInUse,
        _ when error.HResult is DiskFull or HandleDiskFull=>UiStrings.ErrorDiskFull,
        _ when WrittenByScout(error)=>null,
        FileNotFoundException or DirectoryNotFoundException or DriveNotFoundException=>UiStrings.ErrorMissing,
        UnauthorizedAccessException or SecurityException=>UiStrings.ErrorNoPermission,
        HttpRequestException=>UiStrings.ErrorNoConnection,
        TimeoutException or OperationCanceledException=>UiStrings.ErrorTooSlow,
        _=>UiStrings.ErrorUnknown
    };

    internal static string Text(Exception error,string? language)
    {
        while(error is AggregateException {InnerException:{} inner})error=inner;
        return Reason(error) is {} reason?ScoutLocalization.Text(reason,language):error.Message;
    }

    /// <summary>What to copy when asking for help: the class, the code and the original words.</summary>
    internal static string Technical(Exception error)=>$"{error.GetType().Name} (0x{error.HResult:X8})\n{error.Message}";

    // The method that threw tells apart Scout's own sentences from those of the system.
    static bool WrittenByScout(Exception error)=>!string.IsNullOrWhiteSpace(error.Message)&&error.TargetSite?.Module.Assembly.GetName().Name?.StartsWith("Scout",StringComparison.Ordinal)==true;
}
