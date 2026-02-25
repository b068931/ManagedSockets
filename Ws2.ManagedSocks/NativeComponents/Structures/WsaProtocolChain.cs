using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

/// <summary>
/// https://learn.microsoft.com/en-us/windows/win32/api/winsock2/ns-winsock2-wsaprotocolchain
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal unsafe struct WsaProtocolChain
{
    public int ChainLen;
    public fixed uint ChainEntries[Ws2Dll.MaxProtocolChain];
}