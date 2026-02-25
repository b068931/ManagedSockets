using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// <see href="https://learn.microsoft.com/en-us/windows/win32/api/winsock/ns-winsock-wsadata"/>
/// </summary>
[StructLayout(layoutKind: LayoutKind.Sequential)]
internal unsafe struct WsaData
{
    public ushort wVersion;
    public ushort wHighVersion;
    public ushort iMaxSockets;
    public ushort iMaxUdpDg;
    public byte* lpVendorInfo;
    public fixed byte szDescription[Ws2Dll.WsaDescriptionLen + 1];
    public fixed byte szSystemStatus[Ws2Dll.WsaSysStatusLen + 1];
}