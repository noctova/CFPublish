using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace CFPublish.Core;

/// <summary>Artımlı BLAKE3 özeti (yalnızca varsayılan 32 baytlık çıktı).</summary>
public sealed class Blake3
{
    private const int BlockLen = 64, ChunkLen = 1024;
    private const uint ChunkStart = 1, ChunkEnd = 2, Parent = 4, Root = 8;

    private static readonly uint[] Iv =
    [
        0x6A09E667, 0xBB67AE85, 0x3C6EF372, 0xA54FF53A, 0x510E527F, 0x9B05688C, 0x1F83D9AB, 0x5BE0CD19
    ];

    private static readonly byte[] Schedule = BuildSchedule();

    private readonly uint[] _cv = (uint[])Iv.Clone();
    private readonly byte[] _block = new byte[BlockLen];
    private readonly uint[] _stack = new uint[54 * 8];
    private int _blockLen, _blocksCompressed, _stackLen;
    private ulong _chunkCounter;

    private static byte[] BuildSchedule()
    {
        byte[] perm = [2, 6, 3, 10, 7, 0, 4, 13, 1, 11, 12, 5, 9, 14, 15, 8];
        var s = new byte[7 * 16];
        for (var i = 0; i < 16; i++) s[i] = (byte)i;
        for (var r = 1; r < 7; r++)
            for (var i = 0; i < 16; i++)
                s[r * 16 + i] = s[(r - 1) * 16 + perm[i]];
        return s;
    }

    public void Update(ReadOnlySpan<byte> input)
    {
        Span<uint> output = stackalloc uint[16];
        while (!input.IsEmpty)
        {
            if (_blockLen == BlockLen)
            {
                // Tampondaki blok ancak arkasından veri geldiği kesinleşince işlenir.
                if (_blocksCompressed == ChunkLen / BlockLen - 1)
                {
                    Compress(_cv, _block, _chunkCounter, BlockLen, StartFlag | ChunkEnd, output);
                    AddChunk(output[..8]);
                }
                else
                {
                    Compress(_cv, _block, _chunkCounter, BlockLen, StartFlag, output);
                    output[..8].CopyTo(_cv);
                    _blocksCompressed++;
                }
                _blockLen = 0;
            }
            var take = Math.Min(BlockLen - _blockLen, input.Length);
            input[..take].CopyTo(_block.AsSpan(_blockLen));
            _blockLen += take;
            input = input[take..];
        }
    }

    public byte[] Finish()
    {
        Span<uint> output = stackalloc uint[16];
        Span<uint> cv = stackalloc uint[8];
        Span<byte> block = stackalloc byte[BlockLen];
        _cv.CopyTo(cv);
        block.Clear();
        _block.AsSpan(0, _blockLen).CopyTo(block);
        var len = (uint)_blockLen;
        var flags = StartFlag | ChunkEnd;
        var counter = _chunkCounter;

        for (var i = _stackLen - 1; i >= 0; i--)
        {
            Compress(cv, block, counter, len, flags, output);
            WriteParentBlock(_stack.AsSpan(i * 8, 8), output[..8], block);
            Iv.CopyTo(cv);
            counter = 0;
            len = BlockLen;
            flags = Parent;
        }
        Compress(cv, block, 0, len, flags | Root, output);
        var result = new byte[32];
        for (var i = 0; i < 8; i++) BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(i * 4), output[i]);
        return result;
    }

    private uint StartFlag => _blocksCompressed == 0 ? ChunkStart : 0;

    private void AddChunk(ReadOnlySpan<uint> chunkCv)
    {
        Span<uint> cv = stackalloc uint[8];
        Span<uint> output = stackalloc uint[16];
        Span<byte> block = stackalloc byte[BlockLen];
        chunkCv.CopyTo(cv);
        _chunkCounter++;
        for (var total = _chunkCounter; (total & 1) == 0; total >>= 1)
        {
            _stackLen--;
            WriteParentBlock(_stack.AsSpan(_stackLen * 8, 8), cv, block);
            Compress(Iv, block, 0, BlockLen, Parent, output);
            output[..8].CopyTo(cv);
        }
        cv.CopyTo(_stack.AsSpan(_stackLen++ * 8));
        Iv.CopyTo(_cv, 0);
        _blocksCompressed = 0;
    }

    private static void WriteParentBlock(ReadOnlySpan<uint> left, ReadOnlySpan<uint> right, Span<byte> block)
    {
        for (var i = 0; i < 8; i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(block[(i * 4)..], left[i]);
            BinaryPrimitives.WriteUInt32LittleEndian(block[(32 + i * 4)..], right[i]);
        }
    }

    private static void Compress(ReadOnlySpan<uint> cv, ReadOnlySpan<byte> block, ulong counter, uint len, uint flags, Span<uint> o)
    {
        Span<uint> m = stackalloc uint[16];
        for (var i = 0; i < 16; i++) m[i] = BinaryPrimitives.ReadUInt32LittleEndian(block[(i * 4)..]);
        uint v0 = cv[0], v1 = cv[1], v2 = cv[2], v3 = cv[3], v4 = cv[4], v5 = cv[5], v6 = cv[6], v7 = cv[7];
        uint v8 = Iv[0], v9 = Iv[1], v10 = Iv[2], v11 = Iv[3];
        uint v12 = (uint)counter, v13 = (uint)(counter >> 32), v14 = len, v15 = flags;

        for (var r = 0; r < 7; r++)
        {
            var s = Schedule.AsSpan(r * 16, 16);
            G(ref v0, ref v4, ref v8, ref v12, m[s[0]], m[s[1]]);
            G(ref v1, ref v5, ref v9, ref v13, m[s[2]], m[s[3]]);
            G(ref v2, ref v6, ref v10, ref v14, m[s[4]], m[s[5]]);
            G(ref v3, ref v7, ref v11, ref v15, m[s[6]], m[s[7]]);
            G(ref v0, ref v5, ref v10, ref v15, m[s[8]], m[s[9]]);
            G(ref v1, ref v6, ref v11, ref v12, m[s[10]], m[s[11]]);
            G(ref v2, ref v7, ref v8, ref v13, m[s[12]], m[s[13]]);
            G(ref v3, ref v4, ref v9, ref v14, m[s[14]], m[s[15]]);
        }
        o[0] = v0 ^ v8; o[1] = v1 ^ v9; o[2] = v2 ^ v10; o[3] = v3 ^ v11;
        o[4] = v4 ^ v12; o[5] = v5 ^ v13; o[6] = v6 ^ v14; o[7] = v7 ^ v15;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static void G(ref uint a, ref uint b, ref uint c, ref uint d, uint x, uint y)
    {
        a += b + x; d = BitOperations.RotateRight(d ^ a, 16);
        c += d; b = BitOperations.RotateRight(b ^ c, 12);
        a += b + y; d = BitOperations.RotateRight(d ^ a, 8);
        c += d; b = BitOperations.RotateRight(b ^ c, 7);
    }
}
