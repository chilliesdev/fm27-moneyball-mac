using System.Runtime.InteropServices;

namespace AiwbTrace;

// FM returns the first two coordinates in x0. Preserve all of x1, including
// the height and padding. A homogeneous float struct would use s0-s2.
[StructLayout(LayoutKind.Sequential)]
internal struct MatchVector
{
    public ulong Coordinates;
    public ulong Tail;

    public float Across => BitConverter.UInt32BitsToSingle((uint)Coordinates);
    public float Depth => BitConverter.UInt32BitsToSingle((uint)(Coordinates >> 32));

    public MatchVector With(float across, float depth) => new()
    {
        Coordinates = BitConverter.SingleToUInt32Bits(across) | ((ulong)BitConverter.SingleToUInt32Bits(depth) << 32),
        Tail = Tail
    };
}

[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate MatchVector PositionTarget(nint player, nint state, nint source, nint detail,
                                             nint point, nint basePoint, nint context);

// The alternate branch passes the mode in w6 and the context in x7.
[UnmanagedFunctionPointer(CallingConvention.Cdecl)]
internal delegate MatchVector DefensiveTarget(nint player, nint state, nint source, nint detail,
                                              nint point, nint basePoint, int mode, nint context);
