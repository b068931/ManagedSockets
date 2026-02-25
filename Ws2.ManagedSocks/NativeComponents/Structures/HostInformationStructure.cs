using System.Runtime.InteropServices;
using Ws2.ManagedSocks.NativeComponents.DynamicLibraries;

namespace Ws2.ManagedSocks.NativeComponents.Structures
{
    [StructLayout(LayoutKind.Sequential)]
    internal unsafe ref struct HostInformationStructure
    {
        // +1 for null-terminator
        public fixed char NodeName[Ws2Dll.NiMaxHost + 1];
        public fixed char ServiceName[Ws2Dll.NiMaxServ + 1];
    }
}
