using System.Buffers.Binary;
using System.Text;
using SpeexSharp.Native;

namespace EreadWindows.Core.Dict;

/// <summary>
/// Decodes Ogg-encapsulated Speex audio (.spx, commonly bundled inside MDict .mdd archives)
/// into a standard 16-bit PCM WAV byte array playable by WebView2 HTML5 &lt;audio&gt; elements.
/// Ported faithfully from Android OggSpeexDecoder.kt using SpeexSharp native libspeex bindings.
/// </summary>
public static unsafe class OggSpeexDecoder
{
    private static readonly byte[] OggMagic = "OggS"u8.ToArray();
    private static readonly byte[] SpeexMagic = "Speex   "u8.ToArray();

    /// <summary>
    /// Returns true if <paramref name="bytes"/> begins with an Ogg page whose first packet
    /// carries the "Speex   " identification header.
    /// </summary>
    public static bool IsOggSpeex(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 36)
        {
            return false;
        }

        for (int i = 0; i < 4; i++)
        {
            if (bytes[i] != OggMagic[i]) return false;
        }

        int numSegments = bytes[26];
        int payloadOffset = 27 + numSegments;
        if (payloadOffset + SpeexMagic.Length > bytes.Length)
        {
            return false;
        }

        for (int i = 0; i < SpeexMagic.Length; i++)
        {
            if (bytes[payloadOffset + i] != SpeexMagic[i]) return false;
        }

        return true;
    }

    /// <summary>
    /// Decodes an Ogg Speex byte stream to a standard RIFF WAV (PCM 16-bit little-endian) byte array,
    /// or returns null if the input is not a valid Ogg Speex stream or produces no audio.
    /// </summary>
    public static byte[]? DecodeToWav(byte[] oggBytes)
    {
        if (!IsOggSpeex(oggBytes))
        {
            return null;
        }

        var packets = ExtractOggPackets(oggBytes);
        if (packets.Count == 0)
        {
            return null;
        }

        byte[] headerPacket = packets[0];
        if (headerPacket.Length < 80)
        {
            return null;
        }

        for (int i = 0; i < SpeexMagic.Length; i++)
        {
            if (headerPacket[i] != SpeexMagic[i]) return null;
        }

        int rawSampleRate = BinaryPrimitives.ReadInt32LittleEndian(headerPacket.AsSpan(36, 4));
        int modeId = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(headerPacket.AsSpan(40, 4)), 0, 2);
        int channels = Math.Clamp(BinaryPrimitives.ReadInt32LittleEndian(headerPacket.AsSpan(48, 4)), 1, 2);
        int framesPerPacket = Math.Max(1, BinaryPrimitives.ReadInt32LittleEndian(headerPacket.AsSpan(64, 4)));
        int extraHeaders = Math.Max(0, BinaryPrimitives.ReadInt32LittleEndian(headerPacket.AsSpan(68, 4)));

        int sampleRate = rawSampleRate is >= 1000 and <= 192000
            ? rawSampleRate
            : modeId switch
            {
                0 => 8000,
                1 => 16000,
                _ => 32000
            };

        SpeexMode* mode = Speex.LibGetMode(modeId);
        if (mode == null)
        {
            return null;
        }

        void* decoderState = Speex.DecoderInit(mode);
        if (decoderState == null)
        {
            return null;
        }

        SpeexStereoState* stereoState = null;
        SpeexBits bits = default;

        try
        {
            int enh = 1;
            Speex.DecoderCtl(decoderState, (int)SetCoderParameter.Enh, &enh);

            int sr = sampleRate;
            Speex.DecoderCtl(decoderState, (int)SetCoderParameter.SamplingRate, &sr);

            int frameSize = 0;
            Speex.DecoderCtl(decoderState, (int)GetCoderParameter.FrameSize, &frameSize);
            if (frameSize <= 0)
            {
                frameSize = modeId switch
                {
                    0 => 160,
                    1 => 320,
                    _ => 640
                };
            }

            if (channels == 2)
            {
                stereoState = Speex.StereoStateInit();
            }

            using var pcmOut = new MemoryStream(oggBytes.Length * 8);
            short[] frameSamples = new short[frameSize * channels];
            byte[] frameBytes = new byte[frameSamples.Length * 2];

            // Packet 0 = Speex header, packet 1 = comment header, followed by extraHeaders packets
            int firstAudioPacketIndex = 2 + extraHeaders;
            for (int packetIdx = firstAudioPacketIndex; packetIdx < packets.Count; packetIdx++)
            {
                byte[] packet = packets[packetIdx];
                if (packet.Length == 0) continue;

                try
                {
                    fixed (byte* pPacket = packet)
                    {
                        Speex.BitsSetBitBuffer(&bits, pPacket, packet.Length);

                        for (int frame = 0; frame < framesPerPacket; frame++)
                        {
                            int ret;
                            fixed (short* pSamples = frameSamples)
                            {
                                ret = Speex.DecodeInt(decoderState, &bits, pSamples);
                                if (ret == 0 && channels == 2 && stereoState != null)
                                {
                                    Speex.DecodeStereoInt(pSamples, frameSize, stereoState);
                                }
                            }

                            if (ret == -1)
                            {
                                // End of stream in packet
                                break;
                            }
                            if (ret == -2)
                            {
                                // Corrupt packet
                                break;
                            }

                            for (int s = 0; s < frameSamples.Length; s++)
                            {
                                BinaryPrimitives.WriteInt16LittleEndian(frameBytes.AsSpan(s * 2, 2), frameSamples[s]);
                            }
                            pcmOut.Write(frameBytes, 0, frameBytes.Length);
                        }
                    }
                }
                catch
                {
                    if (pcmOut.Length > 0) break;
                    return null;
                }
            }

            byte[] pcmBytes = pcmOut.ToArray();
            if (pcmBytes.Length == 0)
            {
                return null;
            }

            return WrapPcmAsWav(pcmBytes, sampleRate, channels);
        }
        finally
        {
            if (stereoState != null)
            {
                Speex.StereoStateDestroy(stereoState);
            }
            Speex.DecoderDestroy(decoderState);
        }
    }

    /// <summary>
    /// Parses Ogg pages belonging to the first logical bitstream and reassembles complete packets
    /// according to Ogg lacing rules (255-byte segments continue into the next segment/page).
    /// </summary>
    private static List<byte[]> ExtractOggPackets(byte[] data)
    {
        var packets = new List<byte[]>();
        var currentPacket = new MemoryStream();
        int? targetSerial = null;
        int pos = 0;

        while (pos + 27 <= data.Length)
        {
            if (data[pos] != OggMagic[0] ||
                data[pos + 1] != OggMagic[1] ||
                data[pos + 2] != OggMagic[2] ||
                data[pos + 3] != OggMagic[3])
            {
                pos++;
                continue;
            }

            int headerType = data[pos + 5];
            bool isContinued = (headerType & 0x01) != 0;
            int serial = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(pos + 14, 4));
            int numSegments = data[pos + 26];
            int segTableStart = pos + 27;
            int bodyStart = segTableStart + numSegments;
            if (bodyStart > data.Length) break;

            int bodyLen = 0;
            for (int i = 0; i < numSegments; i++)
            {
                bodyLen += data[segTableStart + i];
            }
            if (bodyStart + bodyLen > data.Length) break;

            targetSerial ??= serial;
            if (serial != targetSerial.Value)
            {
                pos = bodyStart + bodyLen;
                continue;
            }

            if (!isContinued && currentPacket.Length > 0)
            {
                packets.Add(currentPacket.ToArray());
                currentPacket = new MemoryStream();
            }

            int dataPos = bodyStart;
            for (int i = 0; i < numSegments; i++)
            {
                int segLen = data[segTableStart + i];
                if (segLen > 0)
                {
                    currentPacket.Write(data, dataPos, segLen);
                    dataPos += segLen;
                }
                if (segLen < 255)
                {
                    packets.Add(currentPacket.ToArray());
                    currentPacket = new MemoryStream();
                }
            }

            pos = bodyStart + bodyLen;
        }

        if (currentPacket.Length > 0)
        {
            packets.Add(currentPacket.ToArray());
        }

        return packets;
    }

    private static byte[] WrapPcmAsWav(byte[] pcmBytes, int sampleRate, int channels)
    {
        const short bitsPerSample = 16;
        int byteRate = sampleRate * channels * (bitsPerSample / 8);
        short blockAlign = (short)(channels * (bitsPerSample / 8));
        int dataSize = pcmBytes.Length;
        int chunkSize = 36 + dataSize;

        byte[] output = new byte[44 + dataSize];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(output, 0);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(4, 4), chunkSize);
        Encoding.ASCII.GetBytes("WAVE").CopyTo(output, 8);
        Encoding.ASCII.GetBytes("fmt ").CopyTo(output, 12);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(16, 4), 16);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(20, 2), 1); // PCM
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(22, 2), (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(24, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(28, 4), byteRate);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(32, 2), blockAlign);
        BinaryPrimitives.WriteInt16LittleEndian(output.AsSpan(34, 2), bitsPerSample);
        Encoding.ASCII.GetBytes("data").CopyTo(output, 36);
        BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(40, 4), dataSize);
        Buffer.BlockCopy(pcmBytes, 0, output, 44, dataSize);
        return output;
    }
}
