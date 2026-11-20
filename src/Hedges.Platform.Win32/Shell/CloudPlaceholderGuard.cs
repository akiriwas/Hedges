using System.Runtime.InteropServices;
using Windows.Win32;

namespace Hedges.Platform.Win32.Shell;

/// <summary>
/// NativeAOT-safe SafeHandle owning an unmanaged Shell ITEMIDLIST* (PIDL) freed via CoTaskMemFree (Arch 02 §2.1).
/// </summary>
public sealed class SafePidlHandle : SafeHandle
{
    public SafePidlHandle() : base(nint.Zero, ownsHandle: true) { }

    public SafePidlHandle(nint existingHandle) : base(nint.Zero, ownsHandle: true)
    {
        SetHandle(existingHandle);
    }

    public override bool IsInvalid => handle == nint.Zero;

    protected override unsafe bool ReleaseHandle()
    {
        if (handle != nint.Zero)
        {
            PInvoke.CoTaskMemFree((void*)handle);
            handle = nint.Zero;
        }
        return true;
    }
}

/// <summary>
/// Enforces NFR-031 (Zero Cloud Files On-Demand Accidental Hydration) across OneDrive, Dropbox, Google Drive & iCloud.
/// Inspects Windows file attributes and IO_REPARSE_TAG_CLOUD* without ever opening file content handles.
/// </summary>
public static class CloudPlaceholderGuard
{
    public const uint FileAttributeOffline = 0x00001000;
    public const uint FileAttributeReparsePoint = 0x00000400;
    public const uint FileAttributeRecallOnOpen = 0x00040000;
    public const uint FileAttributeRecallOnDataAccess = 0x00400000;

    private const uint CloudAttributeMask =
        FileAttributeOffline | FileAttributeRecallOnOpen | FileAttributeRecallOnDataAccess;

    // Microsoft IO_REPARSE_TAG_CLOUD family mask: 0x9000001A .. 0x9000F01A
    private const uint CloudReparseMask = 0xFFFF0FFF;
    private const uint CloudReparseTagBase = 0x9000001A;

    public static bool IsCloudPlaceholder(uint fileAttributes, uint reparseTag = 0)
    {
        if ((fileAttributes & CloudAttributeMask) != 0)
            return true;

        if ((fileAttributes & FileAttributeReparsePoint) != 0 &&
            (reparseTag & CloudReparseMask) == CloudReparseTagBase)
            return true;

        return false;
    }

    public static bool IsCloudPlaceholderPath(string path)
    {
        try
        {
            var attrs = (uint)File.GetAttributes(path);
            return IsCloudPlaceholder(attrs);
        }
        catch
        {
            return false;
        }
    }
}
