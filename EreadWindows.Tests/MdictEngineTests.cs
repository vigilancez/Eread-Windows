using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using EreadWindows.Core.Dict;
using SpeexSharp;
using Xunit;

namespace EreadWindows.Tests;

public class MdictEngineTests
{
    [Fact]
    public void Ripemd128_MatchesOfficialTestVectors()
    {
        Assert.Equal("cdf26213a150dc3ecb610f18f6b38b46", Hex(Ripemd128.Digest(Encoding.ASCII.GetBytes(""))));
        Assert.Equal("86be7afa339d0fc7cfc785e72f578d33", Hex(Ripemd128.Digest(Encoding.ASCII.GetBytes("a"))));
        Assert.Equal("c14a12199c66e4ba84636b0f69144c77", Hex(Ripemd128.Digest(Encoding.ASCII.GetBytes("abc"))));
        Assert.Equal(
            "9e327b3d6e523062afc1132d7df9d1b8",
            Hex(Ripemd128.Digest(Encoding.ASCII.GetBytes("message digest"))));
        Assert.Equal(
            "fd2aa607f71dc8f510714922b371834e",
            Hex(Ripemd128.Digest(Encoding.ASCII.GetBytes("abcdefghijklmnopqrstuvwxyz"))));
    }

    [Fact]
    public void Lemmatizer_GeneratesExpectedEnglishBaseForms()
    {
        Assert.Contains("run", EnglishLemmatizer.GenerateCandidates("running"));
        Assert.Contains("study", EnglishLemmatizer.GenerateCandidates("studies"));
        Assert.Contains("mitigate", EnglishLemmatizer.GenerateCandidates("mitigated"));
        Assert.Contains("child", EnglishLemmatizer.GenerateCandidates("children"));
        Assert.Contains("go", EnglishLemmatizer.GenerateCandidates("went"));
        Assert.Contains("analysis", EnglishLemmatizer.GenerateCandidates("analyses"));
    }

    [Fact]
    public void MdictReader_ParsesV2EncryptedMdxWithRedirectsAndSuggestions()
    {
        var entries = new List<(string Key, byte[] Value)>
        {
            ("apple", Encoding.UTF8.GetBytes("""<div class="def">A crisp fruit.</div>""")),
            ("apples", Encoding.UTF8.GetBytes("@@@LINK=apple")),
            ("ephemeral", Encoding.UTF8.GetBytes("`1`lasting for a very short time")),
            ("mitigate", Encoding.UTF8.GetBytes("<p>make less severe or painful</p>"))
        };

        string tmpMdx = Path.Combine(Path.GetTempPath(), $"test_dict_{Guid.NewGuid():N}.mdx");
        try
        {
            BuildSyntheticV2MdictFile(
                targetPath: tmpMdx,
                entries: entries,
                isMdd: false,
                encryptKeyBlockInfo: true,
                title: "Synthetic Oxford",
                styleSheet: "1\n<span class=\"gloss\">\n</span>");

            using var reader = new MdictReader(tmpMdx, isMdd: false);
            Assert.Equal("Synthetic Oxford", reader.Title);
            Assert.Equal(4L, reader.EntryCount);

            // Exact lookup (case-insensitive)
            var appleHits = reader.LookupWord("Apple");
            Assert.Single(appleHits);
            Assert.Equal("apple", appleHits[0].Headword);
            Assert.Contains("A crisp fruit.", appleHits[0].Html);

            // @@@LINK= redirect resolution
            var redirectHits = reader.LookupWord("apples");
            Assert.Single(redirectHits);
            Assert.Equal("apple", redirectHits[0].Headword);
            Assert.Contains("A crisp fruit.", redirectHits[0].Html);

            // StyleSheet expansion (`1` -> <span class="gloss">...</span>)
            var ephHits = reader.LookupWord("ephemeral");
            Assert.Single(ephHits);
            Assert.Equal("""<span class="gloss">lasting for a very short time</span>""", ephHits[0].Html);

            // Prefix suggestions
            var suggestions = reader.SuggestWords("miti", limit: 5);
            Assert.Contains("mitigate", suggestions);
        }
        finally
        {
            if (File.Exists(tmpMdx)) File.Delete(tmpMdx);
        }
    }

    [Fact]
    public void MdictReader_ParsesV2MddBinaryResources()
    {
        byte[] cssBytes = Encoding.UTF8.GetBytes("body { color: #112233; }");
        byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
        var entries = new List<(string Key, byte[] Value)>
        {
            (@"\img\logo.png", pngBytes),
            (@"\style.css", cssBytes)
        };

        string tmpMdd = Path.Combine(Path.GetTempPath(), $"test_res_{Guid.NewGuid():N}.mdd");
        try
        {
            BuildSyntheticV2MdictFile(
                targetPath: tmpMdd,
                entries: entries,
                isMdd: true,
                encryptKeyBlockInfo: true,
                title: "Synthetic Resources",
                styleSheet: string.Empty);

            using var mdd = new MdictReader(tmpMdd, isMdd: true);
            byte[]? resolvedCss = mdd.ReadResource("style.css");
            Assert.NotNull(resolvedCss);
            Assert.Equal(cssBytes, resolvedCss);

            byte[]? resolvedPng = mdd.ReadResource("img/logo.png");
            Assert.NotNull(resolvedPng);
            Assert.Equal(pngBytes, resolvedPng);
        }
        finally
        {
            if (File.Exists(tmpMdd)) File.Delete(tmpMdd);
        }
    }

    [Fact]
    public async Task DictionaryRepository_ZeroCopyScanAndLemmaFallbackWorks()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"eread_dict_test_{Guid.NewGuid():N}");
        string subDir = Path.Combine(tempDir, "Oxford");
        Directory.CreateDirectory(subDir);

        try
        {
            string mdxPath = Path.Combine(subDir, "oxford.mdx");
            string mddPath = Path.Combine(subDir, "oxford.mdd");
            string cssPath = Path.Combine(subDir, "oxford.css");
            string iniPath = Path.Combine(subDir, "config.ini");

            File.WriteAllText(cssPath, ".def { color: navy; }");
            File.WriteAllText(iniPath, "var cfg = 1;");

            BuildSyntheticV2MdictFile(
                targetPath: mdxPath,
                entries:
                [
                    ("mitigate", Encoding.UTF8.GetBytes("""<div class="def">make less severe</div><a href="sound://uk/mitigate.mp3">play</a>"""))
                ],
                isMdd: false,
                encryptKeyBlockInfo: true,
                title: "Test Oxford",
                styleSheet: string.Empty);

            byte[] mp3Stub = [0x49, 0x44, 0x33, 0x03, 0x00, 0x00];
            BuildSyntheticV2MdictFile(
                targetPath: mddPath,
                entries: [(@"\uk\mitigate.mp3", mp3Stub)],
                isMdd: true,
                encryptKeyBlockInfo: true,
                title: "Test Oxford Res",
                styleSheet: string.Empty);

            using var repo = new DictionaryRepository { BaseUrl = "http://127.0.0.1:54321" };
            var loaded = await repo.ConfigureAndScanAsync([tempDir]);
            Assert.Single(loaded);
            Assert.True(loaded[0].HasMdd);
            Assert.True(loaded[0].HasExternalCss);

            // Lookup inflected form -> lemma fallback to "mitigate"
            var result = await repo.LookupAsync("mitigated");
            Assert.Single(result.Hits);
            Assert.True(result.Hits[0].IsLemmaMatch);
            Assert.Equal("mitigate", result.Hits[0].MatchedWord);
            Assert.Contains("原形: mitigate", result.CombinedHtml);
            Assert.Contains("http://127.0.0.1:54321/d/", result.CombinedHtml);

            // External .ini -> application/javascript
            var iniPayload = repo.ResolveResource(loaded[0].Id, "config.ini");
            Assert.NotNull(iniPayload);
            Assert.Equal("application/javascript", iniPayload!.MimeType);

            // Companion .mdd resource
            var audioPayload = repo.ResolveResource(loaded[0].Id, "uk/mitigate.mp3");
            Assert.NotNull(audioPayload);
            Assert.Equal("audio/mpeg", audioPayload!.MimeType);
            Assert.Equal(mp3Stub, audioPayload.Bytes);
        }
        finally
        {
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void HtmlResourceRewriter_SupportsTldIniConfigAndUnquotedResourceUrls()
    {
        Assert.Contains("ini", HtmlResourceRewriter.AllowedExtensions);
        Assert.Contains("json", HtmlResourceRewriter.AllowedExtensions);
        Assert.Equal("application/javascript", HtmlResourceRewriter.GuessMimeType("config.ini"));
        Assert.Equal("application/javascript", HtmlResourceRewriter.GuessMimeType("fy.js"));
        Assert.Equal("text/css", HtmlResourceRewriter.GuessMimeType("p.css"));

        string prefix = $"{HtmlResourceRewriter.DefaultVirtualHost}/d/dict_0/";
        string rawHtml = """
            <link rel=stylesheet href=p.css>
            <script src=config.ini></script>
            <script src="./fy.js"></script>
            <img src=cluk.png/>
            <a href="sound://uk/hello.mp3">play</a>
            <a href="entry://world">world</a>
            <a href="#section">jump</a>
            """;

        string rewritten = HtmlResourceRewriter.RewriteEntryResourceUrls(rawHtml, prefix, "dict_0");
        Assert.Contains($"""href="{prefix}p.css" """, rewritten.Replace(">", " >"));
        Assert.Contains($"""href="{prefix}p.css""", rewritten);
        Assert.Contains($"""src="{prefix}config.ini""", rewritten);
        Assert.Contains($"""src="{prefix}fy.js""", rewritten);
        Assert.Contains($"""<img src="{prefix}cluk.png"/>""", rewritten);
        Assert.Contains("""href="sound://dict_0/uk/hello.mp3" """, rewritten.Replace(">", " >"));
        Assert.Contains("""href="entry://world" """, rewritten.Replace(">", " >"));
        Assert.Contains("""href="#section" """, rewritten.Replace(">", " >"));
    }

    [Fact]
    public async Task DictionaryRepository_CustomOrderControlsListingLookupAndHtmlPriority()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"eread_order_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            BuildSyntheticV2MdictFile(
                Path.Combine(tmpDir, "A_Dict.mdx"),
                [("apple", Encoding.UTF8.GetBytes("<p>Definition from A</p>"))],
                isMdd: false,
                encryptKeyBlockInfo: true,
                title: "Dict A",
                styleSheet: string.Empty);

            BuildSyntheticV2MdictFile(
                Path.Combine(tmpDir, "B_Dict.mdx"),
                [("apple", Encoding.UTF8.GetBytes("<p>Definition from B</p>"))],
                isMdd: false,
                encryptKeyBlockInfo: true,
                title: "Dict B",
                styleSheet: string.Empty);

            BuildSyntheticV2MdictFile(
                Path.Combine(tmpDir, "C_Dict.mdx"),
                [("apple", Encoding.UTF8.GetBytes("<p>Definition from C</p>"))],
                isMdd: false,
                encryptKeyBlockInfo: true,
                title: "Dict C",
                styleSheet: string.Empty);

            using var repo = new DictionaryRepository();
            var initial = await repo.ConfigureAndScanAsync([tmpDir]);
            Assert.Equal(["Dict A", "Dict B", "Dict C"], initial.Select(d => d.Title).ToArray());

            string idA = initial[0].Id;
            string idB = initial[1].Id;
            string idC = initial[2].Id;

            // Move B above A: [B, A, C]
            var reordered = await repo.SetDictionaryOrderAsync([idB, idA, idC]);
            Assert.Equal(["Dict B", "Dict A", "Dict C"], reordered.Select(d => d.Title).ToArray());
            Assert.Equal(["Dict B", "Dict A", "Dict C"], repo.GetLoadedDictionaries().Select(d => d.Title).ToArray());

            var lookup = await repo.LookupAsync("apple");
            Assert.Equal(["Dict B", "Dict A", "Dict C"], lookup.Hits.Select(h => h.DictTitle).ToArray());
            int idxB = lookup.CombinedHtml.IndexOf("Definition from B", StringComparison.Ordinal);
            int idxA = lookup.CombinedHtml.IndexOf("Definition from A", StringComparison.Ordinal);
            int idxC = lookup.CombinedHtml.IndexOf("Definition from C", StringComparison.Ordinal);
            Assert.True(idxB >= 0 && idxB < idxA && idxA < idxC);

            // Re-scanning with persisted order keeps [C, B, A]
            var rescanned = await repo.ConfigureAndScanAsync([tmpDir], orderedIds: [idC, idB, idA]);
            Assert.Equal(["Dict C", "Dict B", "Dict A"], rescanned.Select(d => d.Title).ToArray());
        }
        finally
        {
            if (Directory.Exists(tmpDir))
            {
                Directory.Delete(tmpDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task DictionaryRepository_CachesLookupResultsInvalidatesOnChangesAndIncludesZoomAwarePopup()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"eread_cache_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            BuildSyntheticV2MdictFile(
                Path.Combine(tmpDir, "a_dict.mdx"),
                [("apple", Encoding.UTF8.GetBytes("<p>A crisp fruit.</p>"))],
                isMdd: false,
                encryptKeyBlockInfo: false,
                title: "Dict A",
                styleSheet: string.Empty);

            using var repo = new DictionaryRepository();
            var loaded = await repo.ConfigureAndScanAsync([tmpDir]);
            string dictId = Assert.Single(loaded).Id;

            var firstDark = await repo.LookupAsync("apple", darkMode: true);
            var secondDark = await repo.LookupAsync("apple", darkMode: true);
            Assert.Same(firstDark, secondDark);

            // Light mode caches separately
            var light = await repo.LookupAsync("apple", darkMode: false);
            Assert.NotSame(firstDark, light);

            // Unified selection bridge (context extraction, right-click summon & scroll rect sync) present in generated HTML
            Assert.Contains("type: 'selection'", firstDark.CombinedHtml);
            Assert.Contains("type: 'rightClick'", firstDark.CombinedHtml);
            Assert.Contains("addEventListener('scroll'", firstDark.CombinedHtml);

            // Disabling dictionary invalidates cache immediately
            await repo.SetDictionaryEnabledAsync(dictId, enabled: false);
            var afterDisable = await repo.LookupAsync("apple", darkMode: true);
            Assert.Empty(afterDisable.Hits);

            // Re-enabling produces fresh hit
            await repo.SetDictionaryEnabledAsync(dictId, enabled: true);
            var afterEnable = await repo.LookupAsync("apple", darkMode: true);
            Assert.Single(afterEnable.Hits);
            Assert.NotSame(firstDark, afterEnable);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
            {
                Directory.Delete(tmpDir, recursive: true);
            }
        }
    }

    [Fact]
    public void Lzo1xDecompressor_DecompressesLiteralsAndOverlappingMatch()
    {
        // First literal run: t = 17 + 4 = 21 -> copy 4 bytes "ABCD", then M2 match (len=4, dist=4 -> copy "ABCD"),
        // then end-of-stream marker (0x11, 0x00, 0x00).
        // For t >= 64: mLen = (t >> 5) - 1 + 2 = (t >> 5) + 1; for len=4 -> t >> 5 = 3 (0x60)
        // mPos = op - 1 - ((t >> 2) & 7) - (next << 3); for dist=4 -> (t>>2)&7 = 3 -> 0x0C; state=0 -> t = 0x6C, next = 0x00
        byte[] compressed =
        [
            21, (byte)'A', (byte)'B', (byte)'C', (byte)'D',
            0x6C, 0x00,
            0x11, 0x00, 0x00
        ];

        byte[] decompressed = Lzo1xDecompressor.Decompress(compressed, 0, compressed.Length, 8);
        Assert.Equal("ABCDABCD", Encoding.ASCII.GetString(decompressed));
    }

    [Fact]
    public void OggSpeexDecoder_DecodesUwbSpeexToValidWav()
    {
        Assert.False(OggSpeexDecoder.IsOggSpeex(Encoding.ASCII.GetBytes("ID3\u0003\u0000")));

        const int sampleRate = 32000;
        const int modeId = 2; // Ultra-Wideband (same mode used by The Little Dict .spx files)
        const int channels = 1;

        using var encoder = new SpeexEncoder(SpeexMode.UltraWideband);
        encoder.Quality = 6;
        int frameSamples = encoder.FrameSize;

        short[] pcmSamples = new short[frameSamples];
        for (int i = 0; i < frameSamples; i++)
        {
            pcmSamples[i] = (short)(Math.Sin(2.0 * Math.PI * 440.0 * i / sampleRate) * 12000.0);
        }

        var audioPackets = new List<byte[]>();
        byte[] outBuf = new byte[2048];
        for (int f = 0; f < 4; f++)
        {
            encoder.EncodeInt(pcmSamples, 0, pcmSamples.Length);
            int written = encoder.Write(outBuf, 0, outBuf.Length);
            Assert.True(written > 0);
            audioPackets.Add(outBuf[..written]);
        }

        byte[] spxBytes = BuildSyntheticOggSpeex(modeId, sampleRate, channels, frameSamples, audioPackets);
        Assert.True(OggSpeexDecoder.IsOggSpeex(spxBytes));

        byte[]? wavBytes = OggSpeexDecoder.DecodeToWav(spxBytes);
        Assert.NotNull(wavBytes);
        byte[] wav = wavBytes!;
        Assert.True(wav.Length > 44);
        Assert.Equal("RIFF", Encoding.ASCII.GetString(wav, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(wav, 8, 4));
        Assert.Equal((short)1, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(20, 2))); // PCM
        Assert.Equal((short)channels, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(22, 2)));
        Assert.Equal(sampleRate, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(24, 4)));
        Assert.Equal((short)16, BinaryPrimitives.ReadInt16LittleEndian(wav.AsSpan(34, 2)));
        Assert.Equal(wav.Length - 44, BinaryPrimitives.ReadInt32LittleEndian(wav.AsSpan(40, 4)));
        Assert.True(wav.Length - 44 >= frameSamples * 2 * 4);
    }

    private static byte[] BuildSyntheticOggSpeex(
        int modeId,
        int sampleRate,
        int channels,
        int frameSize,
        List<byte[]> audioPackets)
    {
        // Build 80-byte Speex identification header packet
        byte[] speexHeader = new byte[80];
        Encoding.ASCII.GetBytes("Speex   ").CopyTo(speexHeader, 0);
        Encoding.ASCII.GetBytes("1.2").CopyTo(speexHeader, 8);
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(28, 4), 1); // speex_version_id
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(32, 4), 80); // header_size
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(36, 4), sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(40, 4), modeId);
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(44, 4), 4); // mode_bitstream_version
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(48, 4), channels);
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(52, 4), -1); // bitrate
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(56, 4), frameSize);
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(60, 4), 0); // vbr
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(64, 4), 1); // frames_per_packet
        BinaryPrimitives.WriteInt32LittleEndian(speexHeader.AsSpan(68, 4), 0); // extra_headers

        // Build simple Vorbis-style comment header packet
        byte[] vendor = Encoding.UTF8.GetBytes("UnitTest Speex");
        byte[] commentHeader = new byte[4 + vendor.Length + 4];
        BinaryPrimitives.WriteInt32LittleEndian(commentHeader.AsSpan(0, 4), vendor.Length);
        vendor.CopyTo(commentHeader, 4);
        BinaryPrimitives.WriteInt32LittleEndian(commentHeader.AsSpan(4 + vendor.Length, 4), 0);

        using var ogg = new MemoryStream();
        int seq = 0;
        WriteOggPage(ogg, [speexHeader], headerType: 0x02, serial: 12345, pageSeq: seq++);
        WriteOggPage(ogg, [commentHeader], headerType: 0x00, serial: 12345, pageSeq: seq++);
        WriteOggPage(ogg, audioPackets, headerType: 0x04, serial: 12345, pageSeq: seq++);
        return ogg.ToArray();
    }

    private static void WriteOggPage(Stream dst, List<byte[]> packets, byte headerType, int serial, int pageSeq)
    {
        var segTable = new List<byte>();
        using var body = new MemoryStream();
        foreach (var pkt in packets)
        {
            int remaining = pkt.Length;
            int offset = 0;
            while (remaining >= 255)
            {
                segTable.Add(255);
                body.Write(pkt, offset, 255);
                offset += 255;
                remaining -= 255;
            }
            segTable.Add((byte)remaining);
            if (remaining > 0)
            {
                body.Write(pkt, offset, remaining);
            }
        }

        byte[] header = new byte[27 + segTable.Count];
        Encoding.ASCII.GetBytes("OggS").CopyTo(header, 0);
        header[4] = 0; // version
        header[5] = headerType;
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(14, 4), serial);
        BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(18, 4), pageSeq);
        header[26] = (byte)segTable.Count;
        for (int i = 0; i < segTable.Count; i++)
        {
            header[27 + i] = segTable[i];
        }

        dst.Write(header, 0, header.Length);
        byte[] bodyBytes = body.ToArray();
        dst.Write(bodyBytes, 0, bodyBytes.Length);
    }

    private static void BuildSyntheticV2MdictFile(
        string targetPath,
        List<(string Key, byte[] Value)> entries,
        bool isMdd,
        bool encryptKeyBlockInfo,
        string title,
        string styleSheet)
    {
        Encoding encoding = isMdd ? Encoding.Unicode : Encoding.UTF8;
        int unitWidth = isMdd ? 2 : 1;
        using var output = new MemoryStream();

        string encAttr = encryptKeyBlockInfo ? "2" : "0";
        string encodingAttr = isMdd ? "UTF-16" : "UTF-8";
        string headerXml =
            $"""<Dictionary GeneratedByEngineVersion="2.0" RequiredEngineVersion="2.0" Encrypted="{encAttr}" Encoding="{encodingAttr}" StripKey="Yes" Title="{title}" Description="Unit test dict" StyleSheet="{styleSheet.Replace("\"", "&quot;")}" />""" + '\0';

        byte[] headerBytes = Encoding.Unicode.GetBytes(headerXml);
        uint headerAdler = ComputeAdler32(headerBytes);
        WriteInt32Be(output, headerBytes.Length);
        output.Write(headerBytes, 0, headerBytes.Length);
        WriteUInt32Le(output, headerAdler);

        using var recordStream = new MemoryStream();
        using var keyBlockDecomp = new MemoryStream();
        foreach (var (key, valueBytes) in entries)
        {
            long recOffset = recordStream.Length;
            WriteInt64Be(keyBlockDecomp, recOffset);
            byte[] keyBytes = encoding.GetBytes(key);
            keyBlockDecomp.Write(keyBytes, 0, keyBytes.Length);
            for (int u = 0; u < unitWidth; u++) keyBlockDecomp.WriteByte(0);

            recordStream.Write(valueBytes, 0, valueBytes.Length);
            if (!isMdd)
            {
                for (int u = 0; u < unitWidth; u++) recordStream.WriteByte(0);
            }
        }

        byte[] keyBlockDecompBytes = keyBlockDecomp.ToArray();
        byte[] keyBlockCompEnvelope = ZlibEnvelope(keyBlockDecompBytes);

        byte[] recordDecompBytes = recordStream.ToArray();
        byte[] recordCompEnvelope = ZlibEnvelope(recordDecompBytes);

        using var keyInfoDecomp = new MemoryStream();
        byte[] firstBytes = encoding.GetBytes(entries[0].Key);
        byte[] lastBytes = encoding.GetBytes(entries[^1].Key);
        WriteInt64Be(keyInfoDecomp, entries.Count);
        WriteUInt16Be(keyInfoDecomp, (ushort)(firstBytes.Length / unitWidth));
        keyInfoDecomp.Write(firstBytes, 0, firstBytes.Length);
        for (int u = 0; u < unitWidth; u++) keyInfoDecomp.WriteByte(0);
        WriteUInt16Be(keyInfoDecomp, (ushort)(lastBytes.Length / unitWidth));
        keyInfoDecomp.Write(lastBytes, 0, lastBytes.Length);
        for (int u = 0; u < unitWidth; u++) keyInfoDecomp.WriteByte(0);
        WriteInt64Be(keyInfoDecomp, keyBlockCompEnvelope.Length);
        WriteInt64Be(keyInfoDecomp, keyBlockDecompBytes.Length);

        byte[] keyInfoDecompBytes = keyInfoDecomp.ToArray();
        byte[] keyInfoCompEnvelope = ZlibEnvelope(keyInfoDecompBytes);
        if (encryptKeyBlockInfo)
        {
            keyInfoCompEnvelope = EncryptKeyBlockInfoForTest(keyInfoCompEnvelope);
        }

        using var keyHeaderMs = new MemoryStream();
        WriteInt64Be(keyHeaderMs, 1L);
        WriteInt64Be(keyHeaderMs, entries.Count);
        WriteInt64Be(keyHeaderMs, keyInfoDecompBytes.Length);
        WriteInt64Be(keyHeaderMs, keyInfoCompEnvelope.Length);
        WriteInt64Be(keyHeaderMs, keyBlockCompEnvelope.Length);
        byte[] keyHeader = keyHeaderMs.ToArray();
        output.Write(keyHeader, 0, keyHeader.Length);
        WriteUInt32Be(output, ComputeAdler32(keyHeader));

        output.Write(keyInfoCompEnvelope, 0, keyInfoCompEnvelope.Length);
        output.Write(keyBlockCompEnvelope, 0, keyBlockCompEnvelope.Length);

        using var recIndexMs = new MemoryStream();
        WriteInt64Be(recIndexMs, recordCompEnvelope.Length);
        WriteInt64Be(recIndexMs, recordDecompBytes.Length);
        byte[] recIndex = recIndexMs.ToArray();

        WriteInt64Be(output, 1L);
        WriteInt64Be(output, entries.Count);
        WriteInt64Be(output, recIndex.Length);
        WriteInt64Be(output, recordCompEnvelope.Length);
        output.Write(recIndex, 0, recIndex.Length);
        output.Write(recordCompEnvelope, 0, recordCompEnvelope.Length);

        File.WriteAllBytes(targetPath, output.ToArray());
    }

    private static byte[] EncryptKeyBlockInfoForTest(byte[] envelope)
    {
        byte[] keyInput = new byte[8];
        Buffer.BlockCopy(envelope, 4, keyInput, 0, 4);
        keyInput[4] = 0x95;
        keyInput[5] = 0x36;
        keyInput[6] = 0x00;
        keyInput[7] = 0x00;
        byte[] key = Ripemd128.Digest(keyInput);

        byte[] output = (byte[])envelope.Clone();
        int prev = 0x36;
        for (int i = 8; i < output.Length; i++)
        {
            int idx = i - 8;
            int plain = output[i];
            int xored = plain ^ prev ^ (idx & 0xFF) ^ key[idx % key.Length];
            int cipher = ((xored >> 4) | (xored << 4)) & 0xFF;
            output[i] = (byte)cipher;
            prev = cipher;
        }
        return output;
    }

    private static byte[] ZlibEnvelope(byte[] raw)
    {
        using var compMs = new MemoryStream();
        using (var zlib = new ZLibStream(compMs, CompressionLevel.Optimal, leaveOpen: true))
        {
            zlib.Write(raw, 0, raw.Length);
        }

        byte[] payload = compMs.ToArray();
        using var output = new MemoryStream(8 + payload.Length);
        output.Write([0x02, 0x00, 0x00, 0x00], 0, 4);
        WriteUInt32Be(output, ComputeAdler32(raw));
        output.Write(payload, 0, payload.Length);
        return output.ToArray();
    }

    private static uint ComputeAdler32(byte[] data)
    {
        const uint mod = 65521;
        uint s1 = 1;
        uint s2 = 0;
        foreach (byte b in data)
        {
            s1 = (s1 + b) % mod;
            s2 = (s2 + s1) % mod;
        }
        return (s2 << 16) | s1;
    }

    private static void WriteUInt16Be(Stream s, ushort v)
    {
        Span<byte> buf = stackalloc byte[2];
        BinaryPrimitives.WriteUInt16BigEndian(buf, v);
        s.Write(buf);
    }

    private static void WriteInt32Be(Stream s, int v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buf, v);
        s.Write(buf);
    }

    private static void WriteUInt32Be(Stream s, uint v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(buf, v);
        s.Write(buf);
    }

    private static void WriteUInt32Le(Stream s, uint v)
    {
        Span<byte> buf = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(buf, v);
        s.Write(buf);
    }

    private static void WriteInt64Be(Stream s, long v)
    {
        Span<byte> buf = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buf, v);
        s.Write(buf);
    }

    private static string Hex(byte[] bytes) => Convert.ToHexString(bytes).ToLowerInvariant();
}

