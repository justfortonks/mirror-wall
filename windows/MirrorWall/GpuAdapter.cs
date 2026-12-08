using System.Runtime.InteropServices;

namespace MirrorWall;

/// <summary>
/// The name of the graphics adapter that video is decoded on, for the slot's log. FFmpeg makes its
/// Direct3D 11 device on Windows' default hardware adapter (the first one DXGI lists), so asking DXGI
/// for its first adapter names the same one. Only ever used for that sentence: anything going wrong
/// just means no name.
/// </summary>
internal static unsafe class GpuAdapter
{
    private static string? name;
    private static bool asked;

    /// <summary>E.g. "Intel(R) UHD Graphics 770"; null if it can't be found.</summary>
    public static string? DefaultName()
    {
        if (asked) return name;
        asked = true;
        try
        {
            name = Look();
        }
        catch
        {
            name = null;
        }
        return name;
    }

    // COM calls by hand, by index in each interface's table of methods. IUnknown takes 0 to 2 (the last,
    // Release, is 2) and IDXGIObject 3 to 6, so IDXGIFactory::EnumAdapters is 7, and IDXGIAdapter's own
    // methods start at 7 with EnumOutputs, so GetDesc is 8.
    private static string? Look()
    {
        var factoryId = new Guid("7b7166ec-21c7-44ae-b21a-c9ae321ae369"); // IDXGIFactory
        if (CreateDXGIFactory(ref factoryId, out IntPtr factory) < 0 || factory == IntPtr.Zero) return null;
        try
        {
            var enumAdapters = (delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)(*(IntPtr**)factory)[7];
            IntPtr adapter;
            if (enumAdapters(factory, 0, &adapter) < 0 || adapter == IntPtr.Zero) return null;
            try
            {
                var getDescription = (delegate* unmanaged[Stdcall]<IntPtr, AdapterDescription*, int>)(*(IntPtr**)adapter)[8];
                AdapterDescription description;
                if (getDescription(adapter, &description) < 0) return null;
                string text = new string(description.Description).Trim('\0', ' ');
                return text.Length > 0 ? text : null;
            }
            finally
            {
                Release(adapter);
            }
        }
        finally
        {
            Release(factory);
        }
    }

    private static void Release(IntPtr comObject) =>
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)(*(IntPtr**)comObject)[2])(comObject);

    /// <summary>DXGI_ADAPTER_DESC.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct AdapterDescription
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public long AdapterLuid;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory(ref Guid riid, out IntPtr factory);
}
