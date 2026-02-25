using System.Runtime.InteropServices;

namespace Ws2.ManagedSocks.NativeComponents.Structures;

[StructLayout(LayoutKind.Explicit)]
internal struct OverlappedUnion
{
    [FieldOffset(0)] 
    public uint Offset;

    [FieldOffset(0)]
    public uint OffsetHigh;

    [FieldOffset(0)] 
    public nint Pointer;
}

/// <summary>
/// Compatible with both generic OVERLAPPED structure and WSAOVERLAPPED structure.
/// <see href="https://learn.microsoft.com/en-us/windows/win32/api/minwinbase/ns-minwinbase-overlapped"/>
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct Overlapped
{
    public nint InternalLow;
    public nint InternalHigh;
    public OverlappedUnion DummyUnion;
    public nint hEvent;
}