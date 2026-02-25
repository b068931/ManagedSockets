using System.Runtime.InteropServices;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// Intentionally missing definition for AiAddr structure, as you are required to cast it either way.
/// <see href="https://learn.microsoft.com/en-us/windows/win32/api/ws2def/ns-ws2def-addrinfow"/>
/// </summary>
[StructLayout(layoutKind: LayoutKind.Sequential, CharSet = CharSet.Unicode)]
internal unsafe struct AddrInfoW
{
    public int AiFlags;
    public int AiFamily;
    public int AiSocketType;
    public int AiProtocol;
    public ulong AiAddrLen;
    public char* AiCannonName;
    public nint AiAddr;
    public AddrInfoW* AiNext;
}