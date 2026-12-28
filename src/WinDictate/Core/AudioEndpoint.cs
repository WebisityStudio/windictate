using System.Runtime.InteropServices;

namespace WinDictate.Core;

/// <summary>Looks up a waveIn device's display name without relying on Core Audio enumeration order.</summary>
internal static class AudioEndpoint
{
    // mmddk.h: DRV_RESERVED + 17 and + 18. The size is in bytes, including the UTF-16 terminator.
    private const uint QueryId = 0x0811;
    private const uint QueryIdSize = 0x0812;

    internal static string? FriendlyName(uint waveIndex)
    {
        if (!OperatingSystem.IsWindows() ||
            GetIdSize(waveIndex, QueryIdSize, out uint bytes, 0) != 0 ||
            bytes is < 4 or > 65536 || bytes % 2 != 0)
            return null;

        var id = new byte[bytes];
        if (GetId(waveIndex, QueryId, id, bytes) != 0 || id[^1] != 0 || id[^2] != 0) return null;
        string endpointId = System.Text.Encoding.Unicode.GetString(id, 0, id.Length - 2);
        if (endpointId.Contains('\0')) return null;

        // A disconnected endpoint, disabled audio service or absent property
        // must not prevent the other microphones from appearing in Settings.
        IDeviceEnumerator? devices = null;
        IDevice? device = null;
        IPropertyStore? properties = null;
        try
        {
            devices = (IDeviceEnumerator)new DeviceEnumerator();
            devices.GetDevice(endpointId, out device);
            device.OpenPropertyStore(0, out properties); // STGM_READ
            var key = new PropertyKey { Format = new("A45C254E-DF1C-4EFD-8020-67D146A850E0"), Id = 14 };
            properties.GetValue(ref key, out var value); // PKEY_Device_FriendlyName
            try
            {
                return value.Type == (ushort)VarEnum.VT_LPWSTR ? Marshal.PtrToStringUni(value.Text) : null;
            }
            finally { PropVariantClear(ref value); }
        }
        catch (Exception e) when (e is COMException or UnauthorizedAccessException or
            InvalidCastException or ArgumentException or System.IO.IOException)
        {
            return null;
        }
        finally
        {
            if (properties != null) Marshal.ReleaseComObject(properties);
            if (device != null) Marshal.ReleaseComObject(device);
            if (devices != null) Marshal.ReleaseComObject(devices);
        }
    }

    [DllImport("winmm.dll", EntryPoint = "waveInMessage", ExactSpelling = true)]
    private static extern uint GetIdSize(nuint index, uint message, out uint size, nuint unused);

    [DllImport("winmm.dll", EntryPoint = "waveInMessage", ExactSpelling = true)]
    private static extern uint GetId(nuint index, uint message, [Out] byte[] id, nuint bytes);

    [DllImport("ole32.dll", ExactSpelling = true)]
    private static extern int PropVariantClear(ref PropVariant value);

    [StructLayout(LayoutKind.Sequential)]
    private struct PropertyKey { public Guid Format; public uint Id; }

    // PROPVARIANT occupies 24 bytes on win-x64, including the full native union.
    [StructLayout(LayoutKind.Explicit, Size = 24)]
    private struct PropVariant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public IntPtr Text;
    }

    // Keep unused slots preceding each method in the native vtable.
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class DeviceEnumerator { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceEnumerator
    {
        void EnumAudioEndpoints();
        void GetDefaultAudioEndpoint();
        void GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDevice
    {
        void Activate();
        void OpenPropertyStore(uint access, out IPropertyStore properties);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        void GetCount();
        void GetAt();
        void GetValue(ref PropertyKey key, out PropVariant value);
    }
}
