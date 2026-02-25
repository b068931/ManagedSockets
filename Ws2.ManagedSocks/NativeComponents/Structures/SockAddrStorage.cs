using System.Runtime.InteropServices;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// Prefer using this structure over specific sockaddr structures.
/// https://learn.microsoft.com/en-us/previous-versions/windows/desktop/legacy/ms740504(v=vs.85)
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct SockAddrStorage
{
    public ushort ss_family;
    public fixed byte __ss_pad1[6];
    public long __ss_align;
    public fixed byte __ss_pad2[112];
}