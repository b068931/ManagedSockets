using System.Runtime.InteropServices;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// https://learn.microsoft.com/en-us/windows/win32/api/guiddef/ns-guiddef-guid
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct Guid
{
    public uint Data1;
    public ushort Data2;
    public ushort Data3;
    public fixed byte Data4[8];
}