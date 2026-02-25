using System.Runtime.InteropServices;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// https://learn.microsoft.com/en-us/windows/win32/api/ws2def/ns-ws2def-wsabuf
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WsaBuf
{
    public uint len;
    public byte* buf;
}