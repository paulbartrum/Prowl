// This file is part of the Prowl Game Engine
// Licensed under the MIT License. See the LICENSE file in the project root for details.

using System.Buffers;

namespace Prowl.Aperture;

/// <summary>
/// Where every working buffer in the library comes from. A buffer rented here must be returned here.
/// </summary>
// The runtime's shared pools, which give up buffers that go unused. Pools made with ArrayPool.Create keep theirs for
// good, which comes to hundreds of megabytes after one large image.
internal static class BufferPool
{
    /// <summary>Pixel buffers, component planes and row scratch.</summary>
    public static readonly ArrayPool<byte> Bytes = ArrayPool<byte>.Shared;

    /// <summary>Transform coefficients, which run to two bytes a sample.</summary>
    public static readonly ArrayPool<short> Shorts = ArrayPool<short>.Shared;

    /// <summary>Row sized intermediates.</summary>
    public static readonly ArrayPool<int> Ints = ArrayPool<int>.Shared;

    /// <summary>Whole pictures held as packed colour, which is how the animated formats build one.</summary>
    public static readonly ArrayPool<uint> Uints = ArrayPool<uint>.Shared;

    /// <summary>Quantisation and palette tables, which are small and numerous.</summary>
    public static readonly ArrayPool<ushort> UShorts = ArrayPool<ushort>.Shared;

    /// <summary>Linear float surfaces, which the processing operations work on.</summary>
    public static readonly ArrayPool<float> Floats = ArrayPool<float>.Shared;

    /// <summary>Wide scratch, for the code tables an entropy coder builds a block at a time.</summary>
    public static readonly ArrayPool<long> Longs = ArrayPool<long>.Shared;
}
