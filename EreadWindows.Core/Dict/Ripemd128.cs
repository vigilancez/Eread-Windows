using System.Numerics;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Pure-C# implementation of the RIPEMD-128 cryptographic hash function,
/// used by MDict v2.0 (Encrypted="2") to derive the key-block-info decryption key.
/// </summary>
public static class Ripemd128
{
    private static readonly int[] RL =
    [
        0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15,
        7, 4, 13, 1, 10, 6, 15, 3, 12, 0, 9, 5, 2, 14, 11, 8,
        3, 10, 14, 4, 9, 15, 8, 1, 2, 7, 0, 6, 13, 11, 5, 12,
        1, 9, 11, 10, 0, 8, 12, 4, 13, 3, 7, 15, 14, 5, 6, 2
    ];

    private static readonly int[] RR =
    [
        5, 14, 7, 0, 9, 2, 11, 4, 13, 6, 15, 8, 1, 10, 3, 12,
        6, 11, 3, 7, 0, 13, 5, 10, 14, 15, 8, 12, 4, 9, 1, 2,
        15, 5, 1, 3, 7, 14, 6, 9, 11, 8, 12, 2, 10, 0, 4, 13,
        8, 6, 4, 1, 3, 11, 15, 0, 5, 12, 2, 13, 9, 7, 10, 14
    ];

    private static readonly int[] SL =
    [
        11, 14, 15, 12, 5, 8, 7, 9, 11, 13, 14, 15, 6, 7, 9, 8,
        7, 6, 8, 13, 11, 9, 7, 15, 7, 12, 15, 9, 11, 7, 13, 12,
        11, 13, 6, 7, 14, 9, 13, 15, 14, 8, 13, 6, 5, 12, 7, 5,
        11, 12, 14, 15, 14, 15, 9, 8, 9, 14, 5, 6, 8, 6, 5, 12
    ];

    private static readonly int[] SR =
    [
        8, 9, 9, 11, 13, 15, 15, 5, 7, 7, 8, 11, 14, 14, 12, 6,
        9, 13, 15, 7, 12, 8, 9, 11, 7, 7, 12, 7, 6, 15, 13, 11,
        9, 7, 15, 11, 8, 6, 6, 14, 12, 13, 5, 14, 13, 13, 7, 5,
        15, 5, 8, 11, 14, 14, 6, 14, 6, 9, 12, 9, 12, 5, 15, 8
    ];

    public static byte[] Digest(byte[] input)
    {
        unchecked
        {
            ulong bitLen = (ulong)input.Length * 8UL;
            int padLen = ((56 - (input.Length + 1) % 64) + 64) % 64;
            byte[] padded = new byte[input.Length + 1 + padLen + 8];
            Buffer.BlockCopy(input, 0, padded, 0, input.Length);
            padded[input.Length] = 0x80;
            for (int i = 0; i < 8; i++)
            {
                padded[padded.Length - 8 + i] = (byte)((bitLen >> (8 * i)) & 0xFFUL);
            }

            uint h0 = 0x67452301u;
            uint h1 = 0xEFCDAB89u;
            uint h2 = 0x98BADCFEu;
            uint h3 = 0x10325476u;

            uint[] x = new uint[16];
            int offset = 0;
            while (offset < padded.Length)
            {
                for (int i = 0; i < 16; i++)
                {
                    int baseIdx = offset + i * 4;
                    x[i] = (uint)padded[baseIdx]
                        | ((uint)padded[baseIdx + 1] << 8)
                        | ((uint)padded[baseIdx + 2] << 16)
                        | ((uint)padded[baseIdx + 3] << 24);
                }

                uint al = h0, bl = h1, cl = h2, dl = h3;
                uint ar = h0, br = h1, cr = h2, dr = h3;

                for (int j = 0; j < 64; j++)
                {
                    uint fL, kL, fR, kR;
                    switch (j >> 4)
                    {
                        case 0:
                            fL = bl ^ cl ^ dl;
                            kL = 0x00000000u;
                            fR = (br & dr) | (cr & ~dr);
                            kR = 0x50A28BE6u;
                            break;
                        case 1:
                            fL = (bl & cl) | (~bl & dl);
                            kL = 0x5A827999u;
                            fR = (br | ~cr) ^ dr;
                            kR = 0x5C4DD124u;
                            break;
                        case 2:
                            fL = (bl | ~cl) ^ dl;
                            kL = 0x6ED9EBA1u;
                            fR = (br & cr) | (~br & dr);
                            kR = 0x6D703EF3u;
                            break;
                        default:
                            fL = (bl & dl) | (cl & ~dl);
                            kL = 0x8F1BBCDCu;
                            fR = br ^ cr ^ dr;
                            kR = 0x00000000u;
                            break;
                    }

                    uint tL = BitOperations.RotateLeft(al + fL + x[RL[j]] + kL, SL[j]);
                    al = dl;
                    dl = cl;
                    cl = bl;
                    bl = tL;

                    uint tR = BitOperations.RotateLeft(ar + fR + x[RR[j]] + kR, SR[j]);
                    ar = dr;
                    dr = cr;
                    cr = br;
                    br = tR;
                }

                uint t = h1 + cl + dr;
                h1 = h2 + dl + ar;
                h2 = h3 + al + br;
                h3 = h0 + bl + cr;
                h0 = t;

                offset += 64;
            }

            byte[] output = new byte[16];
            WriteUInt32Le(output, 0, h0);
            WriteUInt32Le(output, 4, h1);
            WriteUInt32Le(output, 8, h2);
            WriteUInt32Le(output, 12, h3);
            return output;
        }
    }

    private static void WriteUInt32Le(byte[] dst, int offset, uint value)
    {
        dst[offset] = (byte)(value & 0xFFu);
        dst[offset + 1] = (byte)((value >> 8) & 0xFFu);
        dst[offset + 2] = (byte)((value >> 16) & 0xFFu);
        dst[offset + 3] = (byte)((value >> 24) & 0xFFu);
    }
}

