namespace EreadWindows.Core.Dict;

/// <summary>
/// Pure-C# LZO1X decompressor for MDict blocks compressed with compType == 1.
/// </summary>
public static class Lzo1xDecompressor
{
    public static byte[] Decompress(byte[] src, int srcOffset, int srcLen, int expectedSize)
    {
        byte[] dst = new byte[Math.Max(expectedSize, 1)];
        int ip = srcOffset;
        int ipEnd = srcOffset + srcLen;
        int op = 0;

        if (ip >= ipEnd)
        {
            return Array.Empty<byte>();
        }

        int t = src[ip];
        bool skipFirstLiteralRun = false;

        if (t > 17)
        {
            ip++;
            t -= 17;
            if (t < 4)
            {
                // Jump to match_next
                if (op + t <= dst.Length && ip + t <= ipEnd)
                {
                    Buffer.BlockCopy(src, ip, dst, op, t);
                    op += t;
                    ip += t;
                }
                if (ip >= ipEnd) return Trim(dst, op);
                t = src[ip++];
                skipFirstLiteralRun = true;
            }
            else
            {
                if (op + t <= dst.Length && ip + t <= ipEnd)
                {
                    Buffer.BlockCopy(src, ip, dst, op, t);
                    op += t;
                    ip += t;
                }
                if (ip >= ipEnd) return Trim(dst, op);
                t = src[ip++];
                if (t < 16)
                {
                    int mPos = op - (1 + 0x0800);
                    mPos -= t >> 2;
                    mPos -= src[ip++] << 2;
                    CopyMatch(dst, mPos, op, 3);
                    op += 3;
                    int trail = t & 3;
                    if (trail > 0 && ip + trail <= ipEnd && op + trail <= dst.Length)
                    {
                        Buffer.BlockCopy(src, ip, dst, op, trail);
                        op += trail;
                        ip += trail;
                    }
                    if (ip >= ipEnd) return Trim(dst, op);
                    t = src[ip++];
                }
                skipFirstLiteralRun = true;
            }
        }

        while (ip < ipEnd)
        {
            if (!skipFirstLiteralRun)
            {
                t = src[ip++];
                if (t < 16)
                {
                    int litLen = t;
                    if (litLen == 0)
                    {
                        while (ip < ipEnd && src[ip] == 0)
                        {
                            litLen += 255;
                            ip++;
                        }
                        if (ip >= ipEnd) goto Done;
                        litLen += 15 + src[ip++];
                    }
                    litLen += 3;
                    int copyLen = Math.Min(litLen, Math.Min(dst.Length - op, ipEnd - ip));
                    if (copyLen > 0)
                    {
                        Buffer.BlockCopy(src, ip, dst, op, copyLen);
                        op += copyLen;
                        ip += copyLen;
                    }
                    if (ip >= ipEnd) goto Done;
                    t = src[ip++];
                    if (t < 16)
                    {
                        int mPos = op - (1 + 0x0800);
                        mPos -= t >> 2;
                        mPos -= src[ip++] << 2;
                        CopyMatch(dst, mPos, op, 3);
                        op += 3;
                        int trail = t & 3;
                        if (trail > 0 && ip + trail <= ipEnd && op + trail <= dst.Length)
                        {
                            Buffer.BlockCopy(src, ip, dst, op, trail);
                            op += trail;
                            ip += trail;
                        }
                        continue;
                    }
                }
            }

            skipFirstLiteralRun = false;

            while (true)
            {
                int mPos;
                int mLen;
                int state;

                if (t >= 64)
                {
                    mPos = op - 1 - ((t >> 2) & 7) - (src[ip++] << 3);
                    mLen = (t >> 5) - 1 + 2;
                    state = t & 3;
                }
                else if (t >= 32)
                {
                    int len = t & 31;
                    if (len == 0)
                    {
                        while (ip < ipEnd && src[ip] == 0)
                        {
                            len += 255;
                            ip++;
                        }
                        if (ip >= ipEnd) goto Done;
                        len += 31 + src[ip++];
                    }
                    int b0 = src[ip++];
                    int b1 = src[ip++];
                    mPos = op - 1 - ((b0 >> 2) + (b1 << 6));
                    mLen = len + 2;
                    state = b0 & 3;
                }
                else if (t >= 16)
                {
                    int pos = op - ((t & 8) << 11);
                    int len = t & 7;
                    if (len == 0)
                    {
                        while (ip < ipEnd && src[ip] == 0)
                        {
                            len += 255;
                            ip++;
                        }
                        if (ip >= ipEnd) goto Done;
                        len += 7 + src[ip++];
                    }
                    int b0 = src[ip++];
                    int b1 = src[ip++];
                    pos -= (b0 >> 2) + (b1 << 6);
                    if (pos == op)
                    {
                        // End-of-stream marker
                        goto Done;
                    }
                    mPos = pos - 0x4000;
                    mLen = len + 2;
                    state = b0 & 3;
                }
                else
                {
                    mPos = op - 1 - (t >> 2) - (src[ip++] << 2);
                    mLen = 2;
                    state = t & 3;
                }

                CopyMatch(dst, mPos, op, mLen);
                op += mLen;

                if (state == 0)
                {
                    break;
                }

                int copyLen = Math.Min(state, Math.Min(dst.Length - op, ipEnd - ip));
                if (copyLen > 0)
                {
                    Buffer.BlockCopy(src, ip, dst, op, copyLen);
                    op += copyLen;
                    ip += copyLen;
                }
                if (ip >= ipEnd) goto Done;
                t = src[ip++];
            }
        }

    Done:
        return Trim(dst, op);
    }

    private static void CopyMatch(byte[] dst, int srcPos, int dstPos, int length)
    {
        if (srcPos < 0 || dstPos >= dst.Length)
        {
            return;
        }

        int maxLen = Math.Min(length, dst.Length - dstPos);
        for (int i = 0; i < maxLen; i++)
        {
            int s = srcPos + i;
            if (s < 0 || s >= dst.Length)
            {
                break;
            }
            dst[dstPos + i] = dst[s];
        }
    }

    private static byte[] Trim(byte[] dst, int op)
    {
        if (op == dst.Length)
        {
            return dst;
        }

        byte[] trimmed = new byte[op];
        Buffer.BlockCopy(dst, 0, trimmed, 0, op);
        return trimmed;
    }
}

