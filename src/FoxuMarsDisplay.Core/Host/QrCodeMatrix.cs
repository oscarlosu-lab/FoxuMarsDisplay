using System.Text;
using SkiaSharp;

namespace FoxuMarsDisplay.Core.Host;

/// <summary>
/// Dependency-free ISO/IEC 18004 Byte-mode QR code encoder (ECC Level M, Versions 1..10).
/// </summary>
public sealed class QrCodeMatrix
{
    private readonly bool[,] _modules;
    public int Version { get; }
    public int Size { get; }

    public bool this[int y, int x] => _modules[y, x];

    private sealed record VersionSpec(
        int Version,
        int Group1Blocks,
        int Group1DataCodewords,
        int Group2Blocks,
        int Group2DataCodewords,
        int EccCodewordsPerBlock,
        int[] AlignmentCenters)
    {
        public int TotalDataCodewords => Group1Blocks * Group1DataCodewords + Group2Blocks * Group2DataCodewords;
    }

    // ISO/IEC 18004 Table 9 & Table E.1 — ECC Level M, Versions 1..10
    private static readonly VersionSpec[] Specs =
    [
        new(1,  1, 16, 0,  0, 10, []),
        new(2,  1, 28, 0,  0, 16, [6, 18]),
        new(3,  1, 44, 0,  0, 26, [6, 22]),
        new(4,  2, 32, 0,  0, 18, [6, 26]),
        new(5,  2, 43, 0,  0, 24, [6, 30]),
        new(6,  4, 27, 0,  0, 16, [6, 34]),
        new(7,  4, 31, 0,  0, 18, [6, 22, 38]),
        new(8,  2, 38, 2, 39, 22, [6, 24, 42]),
        new(9,  3, 36, 2, 37, 22, [6, 26, 46]),
        new(10, 4, 43, 1, 44, 26, [6, 28, 50])
    ];

    private QrCodeMatrix(int version, bool[,] modules)
    {
        Version = version;
        Size = modules.GetLength(0);
        _modules = modules;
    }

    public static QrCodeMatrix Encode(string text)
    {
        if (text is null)
            throw new ArgumentNullException(nameof(text));

        byte[] data = Encoding.UTF8.GetBytes(text);
        VersionSpec? chosen = null;
        foreach (var spec in Specs)
        {
            int countBits = spec.Version <= 9 ? 8 : 16;
            int neededBits = 4 + countBits + data.Length * 8;
            if (neededBits <= spec.TotalDataCodewords * 8)
            {
                chosen = spec;
                break;
            }
        }

        if (chosen is null)
            throw new ArgumentException($"QR payload too long ({data.Length} UTF-8 bytes; max is 213 for V10-M).");

        byte[] codewords = BuildInterleavedCodewords(data, chosen);
        int size = 17 + chosen.Version * 4;

        var baseModules = new bool[size, size];
        var isFunction = new bool[size, size];

        DrawFinderPattern(baseModules, isFunction, 0, 0);
        DrawFinderPattern(baseModules, isFunction, size - 7, 0);
        DrawFinderPattern(baseModules, isFunction, 0, size - 7);
        DrawTimingPatterns(baseModules, isFunction, size);
        DrawAlignmentPatterns(baseModules, isFunction, chosen.AlignmentCenters);

        // Dark module
        SetFunctionModule(baseModules, isFunction, 8, 4 * chosen.Version + 9, true);

        // Reserve format info strips
        ReserveFormatInfo(isFunction, size);

        // Draw version info for V7+
        if (chosen.Version >= 7)
            DrawVersionInfo(baseModules, isFunction, size, chosen.Version);

        // Place data bits in zig-zag order
        PlaceDataBits(baseModules, isFunction, size, codewords);

        // Pick best mask (0..7) by ISO N1-N4 penalty score
        int bestMask = 0;
        int bestPenalty = int.MaxValue;
        bool[,]? bestGrid = null;

        for (int mask = 0; mask < 8; mask++)
        {
            var candidate = (bool[,])baseModules.Clone();
            ApplyMask(candidate, isFunction, size, mask);
            DrawFormatInfo(candidate, size, mask);
            int penalty = ComputePenalty(candidate, size);
            if (penalty < bestPenalty)
            {
                bestPenalty = penalty;
                bestMask = mask;
                bestGrid = candidate;
            }
        }

        return new QrCodeMatrix(chosen.Version, bestGrid!);
    }

    public byte[] RenderPngBytes(int pixelsPerModule = 6, int quietZoneModules = 4)
    {
        int ppm = Math.Clamp(pixelsPerModule, 1, 32);
        int qz = Math.Clamp(quietZoneModules, 0, 16);
        int imgSize = (Size + qz * 2) * ppm;

        using var bmp = new SKBitmap(imgSize, imgSize, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(SKColors.White);

        using var darkPaint = new SKPaint { Color = SKColors.Black, IsAntialias = false, Style = SKPaintStyle.Fill };
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                if (_modules[y, x])
                {
                    canvas.DrawRect((x + qz) * ppm, (y + qz) * ppm, ppm, ppm, darkPaint);
                }
            }
        }

        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        return data.ToArray();
    }

    private static byte[] BuildInterleavedCodewords(byte[] data, VersionSpec spec)
    {
        var bits = new List<int>(spec.TotalDataCodewords * 8);
        AppendBits(bits, 0b0100, 4); // Byte mode
        AppendBits(bits, data.Length, spec.Version <= 9 ? 8 : 16);
        foreach (byte b in data)
            AppendBits(bits, b, 8);

        int capacityBits = spec.TotalDataCodewords * 8;
        int terminator = Math.Min(4, capacityBits - bits.Count);
        AppendBits(bits, 0, terminator);

        while (bits.Count % 8 != 0)
            bits.Add(0);

        var dataBytes = new byte[spec.TotalDataCodewords];
        int byteCount = bits.Count / 8;
        for (int i = 0; i < byteCount; i++)
        {
            int val = 0;
            for (int b = 0; b < 8; b++)
                val = (val << 1) | bits[i * 8 + b];
            dataBytes[i] = (byte)val;
        }

        byte[] pads = [0xEC, 0x11];
        for (int i = byteCount; i < dataBytes.Length; i++)
            dataBytes[i] = pads[(i - byteCount) & 1];

        var dataBlocks = new List<byte[]>();
        var eccBlocks = new List<byte[]>();
        byte[] generator = BuildRsGenerator(spec.EccCodewordsPerBlock);

        int offset = 0;
        for (int i = 0; i < spec.Group1Blocks; i++)
        {
            byte[] block = new byte[spec.Group1DataCodewords];
            Buffer.BlockCopy(dataBytes, offset, block, 0, block.Length);
            offset += block.Length;
            dataBlocks.Add(block);
            eccBlocks.Add(ComputeRsRemainder(block, generator));
        }

        for (int i = 0; i < spec.Group2Blocks; i++)
        {
            byte[] block = new byte[spec.Group2DataCodewords];
            Buffer.BlockCopy(dataBytes, offset, block, 0, block.Length);
            offset += block.Length;
            dataBlocks.Add(block);
            eccBlocks.Add(ComputeRsRemainder(block, generator));
        }

        var result = new List<byte>(spec.TotalDataCodewords + (spec.Group1Blocks + spec.Group2Blocks) * spec.EccCodewordsPerBlock);
        int maxDataLen = dataBlocks.Max(b => b.Length);
        for (int i = 0; i < maxDataLen; i++)
        {
            foreach (var blk in dataBlocks)
            {
                if (i < blk.Length)
                    result.Add(blk[i]);
            }
        }

        for (int i = 0; i < spec.EccCodewordsPerBlock; i++)
        {
            foreach (var ecc in eccBlocks)
                result.Add(ecc[i]);
        }

        return result.ToArray();
    }

    private static void AppendBits(List<int> bits, int value, int length)
    {
        for (int i = length - 1; i >= 0; i--)
            bits.Add((value >> i) & 1);
    }

    public static byte GfMultiply(byte x, byte y)
    {
        int z = 0;
        for (int i = 7; i >= 0; i--)
        {
            z = (z << 1) ^ ((z >> 7) * 0x11D);
            z ^= ((y >> i) & 1) * x;
        }
        return (byte)z;
    }

    public static byte[] BuildRsGenerator(int degree)
    {
        byte[] result = new byte[degree];
        result[degree - 1] = 1;

        byte root = 1;
        for (int i = 0; i < degree; i++)
        {
            for (int j = 0; j < degree; j++)
            {
                result[j] = GfMultiply(result[j], root);
                if (j + 1 < degree)
                    result[j] ^= result[j + 1];
            }
            root = GfMultiply(root, 0x02);
        }
        return result;
    }

    public static byte[] ComputeRsRemainder(ReadOnlySpan<byte> data, ReadOnlySpan<byte> generator)
    {
        byte[] rem = new byte[generator.Length];
        foreach (byte b in data)
        {
            byte factor = (byte)(b ^ rem[0]);
            for (int i = 0; i < rem.Length - 1; i++)
                rem[i] = rem[i + 1];
            rem[^1] = 0;
            for (int i = 0; i < generator.Length; i++)
                rem[i] ^= GfMultiply(generator[i], factor);
        }
        return rem;
    }

    private static void SetFunctionModule(bool[,] modules, bool[,] isFunction, int x, int y, bool dark)
    {
        modules[y, x] = dark;
        isFunction[y, x] = true;
    }

    private static void DrawFinderPattern(bool[,] modules, bool[,] isFunction, int ox, int oy)
    {
        int size = modules.GetLength(0);
        for (int dy = -1; dy <= 7; dy++)
        {
            for (int dx = -1; dx <= 7; dx++)
            {
                int x = ox + dx;
                int y = oy + dy;
                if (x < 0 || x >= size || y < 0 || y >= size)
                    continue;

                bool dark = dx >= 0 && dx <= 6 && dy >= 0 && dy <= 6 &&
                            (dx == 0 || dx == 6 || dy == 0 || dy == 6 ||
                             (dx >= 2 && dx <= 4 && dy >= 2 && dy <= 4));
                SetFunctionModule(modules, isFunction, x, y, dark);
            }
        }
    }

    private static void DrawTimingPatterns(bool[,] modules, bool[,] isFunction, int size)
    {
        for (int i = 8; i < size - 8; i++)
        {
            bool dark = (i & 1) == 0;
            if (!isFunction[6, i])
                SetFunctionModule(modules, isFunction, i, 6, dark);
            if (!isFunction[i, 6])
                SetFunctionModule(modules, isFunction, 6, i, dark);
        }
    }

    private static void DrawAlignmentPatterns(bool[,] modules, bool[,] isFunction, int[] centers)
    {
        if (centers.Length == 0)
            return;

        int n = centers.Length;
        for (int i = 0; i < n; i++)
        {
            for (int j = 0; j < n; j++)
            {
                // Skip the three corners occupied by finder patterns
                if ((i == 0 && j == 0) || (i == 0 && j == n - 1) || (i == n - 1 && j == 0))
                    continue;

                int cx = centers[i];
                int cy = centers[j];
                for (int dy = -2; dy <= 2; dy++)
                {
                    for (int dx = -2; dx <= 2; dx++)
                    {
                        int dist = Math.Max(Math.Abs(dx), Math.Abs(dy));
                        SetFunctionModule(modules, isFunction, cx + dx, cy + dy, dist != 1);
                    }
                }
            }
        }
    }

    private static void ReserveFormatInfo(bool[,] isFunction, int size)
    {
        for (int i = 0; i <= 8; i++)
        {
            isFunction[8, i] = true;
            isFunction[i, 8] = true;
        }
        for (int i = size - 8; i < size; i++)
            isFunction[8, i] = true;
        for (int i = size - 7; i < size; i++)
            isFunction[i, 8] = true;
    }

    private static void DrawFormatInfo(bool[,] modules, int size, int mask)
    {
        // ECC level M => format indicator 00 (binary)
        int data = (0b00 << 3) | mask;
        int rem = data;
        for (int i = 0; i < 10; i++)
            rem = (rem << 1) ^ (((rem >> 9) & 1) * 0x537);
        int bits = ((data << 10) | rem) ^ 0x5412;

        // First copy (around top-left finder)
        for (int i = 0; i <= 5; i++)
            modules[i, 8] = ((bits >> i) & 1) != 0;
        modules[7, 8] = ((bits >> 6) & 1) != 0;
        modules[8, 8] = ((bits >> 7) & 1) != 0;
        modules[8, 7] = ((bits >> 8) & 1) != 0;
        for (int i = 9; i < 15; i++)
            modules[8, 14 - i] = ((bits >> i) & 1) != 0;

        // Second copy (top-right and bottom-left)
        for (int i = 0; i < 8; i++)
            modules[8, size - 1 - i] = ((bits >> i) & 1) != 0;
        for (int i = 8; i < 15; i++)
            modules[size - 15 + i, 8] = ((bits >> i) & 1) != 0;
    }

    private static void DrawVersionInfo(bool[,] modules, bool[,] isFunction, int size, int version)
    {
        int rem = version;
        for (int i = 0; i < 12; i++)
            rem = (rem << 1) ^ (((rem >> 11) & 1) * 0x1F25);
        int bits = (version << 12) | rem;

        for (int i = 0; i < 18; i++)
        {
            bool bit = ((bits >> i) & 1) != 0;
            int a = size - 11 + (i % 3);
            int b = i / 3;
            SetFunctionModule(modules, isFunction, b, a, bit);
            SetFunctionModule(modules, isFunction, a, b, bit);
        }
    }

    private static void PlaceDataBits(bool[,] modules, bool[,] isFunction, int size, byte[] codewords)
    {
        int bitIdx = 0;
        int totalBits = codewords.Length * 8;

        for (int right = size - 1; right >= 1; right -= 2)
        {
            if (right == 6)
                right = 5;

            for (int vert = 0; vert < size; vert++)
            {
                for (int j = 0; j < 2; j++)
                {
                    int x = right - j;
                    bool upward = ((right + 1) & 2) == 0;
                    int y = upward ? size - 1 - vert : vert;
                    if (!isFunction[y, x] && bitIdx < totalBits)
                    {
                        modules[y, x] = ((codewords[bitIdx >> 3] >> (7 - (bitIdx & 7))) & 1) != 0;
                        bitIdx++;
                    }
                }
            }
        }
    }

    private static void ApplyMask(bool[,] modules, bool[,] isFunction, int size, int mask)
    {
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (isFunction[y, x])
                    continue;

                bool invert = mask switch
                {
                    0 => ((x + y) & 1) == 0,
                    1 => (y & 1) == 0,
                    2 => x % 3 == 0,
                    3 => (x + y) % 3 == 0,
                    4 => ((y / 2) + (x / 3)) % 2 == 0,
                    5 => (x * y) % 2 + (x * y) % 3 == 0,
                    6 => (((x * y) % 2) + ((x * y) % 3)) % 2 == 0,
                    7 => (((x + y) % 2) + ((x * y) % 3)) % 2 == 0,
                    _ => false
                };

                if (invert)
                    modules[y, x] = !modules[y, x];
            }
        }
    }

    private static int ComputePenalty(bool[,] m, int size)
    {
        int penalty = 0;

        // N1: 5+ consecutive same-color modules in row/col
        for (int y = 0; y < size; y++)
        {
            int run = 1;
            for (int x = 1; x < size; x++)
            {
                if (m[y, x] == m[y, x - 1])
                    run++;
                else
                {
                    if (run >= 5) penalty += 3 + (run - 5);
                    run = 1;
                }
            }
            if (run >= 5) penalty += 3 + (run - 5);
        }

        for (int x = 0; x < size; x++)
        {
            int run = 1;
            for (int y = 1; y < size; y++)
            {
                if (m[y, x] == m[y - 1, x])
                    run++;
                else
                {
                    if (run >= 5) penalty += 3 + (run - 5);
                    run = 1;
                }
            }
            if (run >= 5) penalty += 3 + (run - 5);
        }

        // N2: 2x2 blocks
        for (int y = 0; y < size - 1; y++)
        {
            for (int x = 0; x < size - 1; x++)
            {
                bool c = m[y, x];
                if (c == m[y, x + 1] && c == m[y + 1, x] && c == m[y + 1, x + 1])
                    penalty += 3;
            }
        }

        // N3: finder-like pattern 1:1:3:1:1 with 4 light modules on either side
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x <= size - 11; x++)
            {
                if (MatchesFinderPenalty(m, x, y, 1, 0))
                    penalty += 40;
            }
        }
        for (int x = 0; x < size; x++)
        {
            for (int y = 0; y <= size - 11; y++)
            {
                if (MatchesFinderPenalty(m, x, y, 0, 1))
                    penalty += 40;
            }
        }

        // N4: dark ratio balance
        int dark = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                if (m[y, x]) dark++;
        int total = size * size;
        int pct5 = Math.Abs(dark * 20 - total * 10) / total;
        penalty += pct5 * 10;

        return penalty;
    }

    private static bool MatchesFinderPenalty(bool[,] m, int x, int y, int dx, int dy)
    {
        bool At(int i) => m[y + i * dy, x + i * dx];
        // Pattern A: 10111010000
        bool a = At(0) && !At(1) && At(2) && At(3) && At(4) && !At(5) && At(6) &&
                 !At(7) && !At(8) && !At(9) && !At(10);
        // Pattern B: 00001011101
        bool b = !At(0) && !At(1) && !At(2) && !At(3) && At(4) && !At(5) && At(6) &&
                 At(7) && At(8) && !At(9) && At(10);
        return a || b;
    }
}
