using System.Buffers;
using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace FastClip;

/// <summary>Картинка: BGRA, 4 байта на точку, прямая (не умноженная) альфа, строки сверху вниз.</summary>
public sealed record Pixels(int Width, int Height, byte[] Bgra, bool Alpha);

/// <summary>
/// Сжатие без потерь. Картинка режется на независимые полосы по ~4 МБ: их можно жать и распаковывать параллельно.
/// Формат FCI1 (числа little-endian):
///   "FCI1" | width i32 | height i32 | flags u8 (1 = 4 канала, иначе BGR) | rows i32 (строк в полосе)
///   на каждую полосу: mode u8 (0 = как есть, 1 = из B и R вычтен G + фильтр PNG построчно) | length i32
///   затем Brotli-потоки полос подряд
/// </summary>
public static class ImageCodec
{
    const int Head = 17, StripBytes = 4 << 20;
    const long MaxPixels = 500_000_000; // защита от повреждённого заголовка

    /// <summary>fast: в несколько раз быстрее, но файл больше. Годится для черновика, который позже сожмут как следует.</summary>
    public static byte[] Encode(Pixels px, bool fast = false)
    {
        int q = fast ? 1 : 5;
        int bpp = px.Alpha ? 4 : 3, w = px.Width, h = px.Height, stride = checked(w * bpp);
        int rows = Math.Max(1, StripBytes / stride), n = (h + rows - 1) / rows;
        var strips = new (byte mode, byte[] data)[n];
        Parallel.For(0, n, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, i =>
        {
            int y = i * rows, sh = Math.Min(rows, h - y);
            byte[] raw = Pack(px, bpp, y, sh);
            // Интерфейсы лучше жмутся как есть, фото и градиенты — после фильтров. Сначала сравниваем на образце,
            // и только при близком результате сжимаем полосу обоими способами
            int probe = Math.Min(sh, Math.Max(1, (384 << 10) / stride));
            int verdict = 0; // -1 = как есть, 1 = фильтры, 0 = неясно
            if (fast || probe * 3 < sh)
            {
                byte[] part = raw.AsSpan((sh - probe) / 2 * stride, probe * stride).ToArray();
                long pa = Brotli(part, q).Length, pb = Brotli(Filter(SubtractGreen(part, bpp), w, probe, bpp), q).Length;
                verdict = fast ? (pb < pa ? 1 : -1) : pb * 100 < pa * 85 ? 1 : pa * 100 < pb * 85 ? -1 : 0;
            }
            byte[]? a = verdict <= 0 ? Brotli(raw, q) : null, b = verdict >= 0 ? Brotli(Filter(SubtractGreen(raw, bpp), w, sh, bpp), q) : null;
            strips[i] = a is null || b is not null && b.Length < a.Length ? ((byte)1, b!) : ((byte)0, a);
        });
        var o = new byte[Head + 5 * n + strips.Sum(s => (long)s.data.Length)];
        "FCI1"u8.CopyTo(o);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(4), w);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(8), h);
        o[12] = (byte)(px.Alpha ? 1 : 0);
        BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(13), rows);
        int at = Head + 5 * n;
        for (int i = 0; i < n; i++)
        {
            o[Head + 5 * i] = strips[i].mode;
            BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(Head + 5 * i + 1), strips[i].data.Length);
            strips[i].data.CopyTo(o, at); at += strips[i].data.Length;
        }
        return o;
    }

    public static (int w, int h) Size(ReadOnlySpan<byte> d) =>
        (BinaryPrimitives.ReadInt32LittleEndian(d[4..]), BinaryPrimitives.ReadInt32LittleEndian(d[8..]));

    public static Pixels Decode(byte[] d)
    {
        if (d.Length < Head || !d.AsSpan(0, 4).SequenceEqual("FCI1"u8)) throw new InvalidDataException("Не FCI1");
        var (w, h) = Size(d);
        int rows = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(13)), bpp = (d[12] & 1) != 0 ? 4 : 3;
        if (w <= 0 || h <= 0 || rows <= 0 || (long)w * h > MaxPixels) throw new InvalidDataException("Размер картинки");
        int stride = checked(w * bpp), n = (int)(((long)h + rows - 1) / rows);
        if (d.Length < Head + 5L * n) throw new InvalidDataException("Обрезанные данные");
        var at = new int[n + 1]; at[0] = Head + 5 * n;
        for (int i = 0; i < n; i++)
        {
            int len = BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(Head + 5 * i + 1));
            if (len < 0 || len > d.Length - at[i]) throw new InvalidDataException("Обрезанные данные");
            at[i + 1] = at[i] + len;
        }
        var o = new byte[checked(w * h * 4)];
        bool ok = true;
        Parallel.For(0, n, i =>
        {
            int y = i * rows, sh = Math.Min(rows, h - y), mode = d[Head + 5 * i], skip = mode;
            int len = sh * (stride + skip);
            byte[] buf = ArrayPool<byte>.Shared.Rent(len);
            try
            {
                if (mode > 1 || !BrotliDecoder.TryDecompress(d.AsSpan(at[i], at[i + 1] - at[i]), buf.AsSpan(0, len), out int got) || got != len || mode == 1 && !Unfilter(buf, w, sh, bpp)) { ok = false; return; }
                for (int r = 0; r < sh; r++)
                {
                    var s = buf.AsSpan(r * (stride + skip) + skip, stride);
                    var t = o.AsSpan((y + r) * w * 4, w * 4);
                    for (int x = 0, k = 0; x < t.Length; x += 4, k += bpp)
                    {
                        byte g = s[k + 1], add = mode == 1 ? g : (byte)0;
                        t[x] = (byte)(s[k] + add); t[x + 1] = g; t[x + 2] = (byte)(s[k + 2] + add);
                        t[x + 3] = bpp == 4 ? s[k + 3] : (byte)255;
                    }
                }
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        });
        return ok ? new(w, h, o, bpp == 4) : throw new InvalidDataException("Повреждённые данные картинки");
    }

    static byte[] Pack(Pixels px, int bpp, int y, int rows)
    {
        var src = px.Bgra.AsSpan(y * px.Width * 4, rows * px.Width * 4);
        if (bpp == 4) return src.ToArray();
        var s = MemoryMarshal.Cast<byte, uint>(src);
        var o = new byte[rows * px.Width * 3];
        for (int i = 0, k = 0; k < o.Length; i++, k += 3) { uint v = s[i]; o[k] = (byte)v; o[k + 1] = (byte)(v >> 8); o[k + 2] = (byte)(v >> 16); }
        return o;
    }

    static byte[] SubtractGreen(byte[] s, int bpp)
    {
        var o = new byte[s.Length];
        for (int i = 0; i + bpp <= s.Length; i += bpp)
        {
            byte g = s[i + 1];
            o[i] = (byte)(s[i] - g); o[i + 1] = g; o[i + 2] = (byte)(s[i + 2] - g);
            if (bpp == 4) o[i + 3] = s[i + 3];
        }
        return o;
    }

    static byte[] Brotli(byte[] s, int quality)
    {
        byte[] t = ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(s.Length));
        try
        {
            if (!BrotliEncoder.TryCompress(s, t, out int n, quality, 24)) throw new InvalidOperationException("Brotli");
            return t.AsSpan(0, n).ToArray();
        }
        finally { ArrayPool<byte>.Shared.Return(t); }
    }

    // --- фильтры PNG: для каждой строки берём тот, у которого меньше сумма |остатков| ---

    static byte[] Filter(byte[] s, int w, int h, int bpp)
    {
        int stride = w * bpp;
        var o = new byte[checked(h * (stride + 1))];
        {
            // слева bpp нулей: сосед «слева» и «слева сверху» читается без проверок; справа запас под вектор
            int pad = bpp, size = pad + stride + 16;
            byte[] cur = new byte[size], up = new byte[size], c = new byte[(stride + 16) * 5];
            for (int y = 0; y < h; y++)
            {
                s.AsSpan(y * stride, stride).CopyTo(cur.AsSpan(pad));
                if (y > 0) s.AsSpan((y - 1) * stride, stride).CopyTo(up.AsSpan(pad));
                int best = Candidates(cur, up, c, stride, pad);
                int at = y * (stride + 1);
                o[at] = (byte)best;
                c.AsSpan(best * (stride + 16), stride).CopyTo(o.AsSpan(at + 1));
            }
        }
        return o;
    }

    static unsafe int Candidates(byte[] cur, byte[] up, byte[] cand, int stride, int pad)
    {
        int cs = stride + 16;
        fixed (byte* pc = cur, pu = up, o = cand)
        {
            byte* v0 = pc + pad, u0 = pu + pad;
            var zero = Vector128<byte>.Zero; var one = Vector128.Create((byte)1);
            for (int x = 0; x < stride; x += 16)
            {
                var v = Vector128.Load(v0 + x); var a = Vector128.Load(v0 + x - pad);
                var b = Vector128.Load(u0 + x); var c = Vector128.Load(u0 + x - pad);
                var avg = Sse2.Average(a, b) - ((a ^ b) & one); // округление вниз, как в PNG
                (v - zero).Store(o + x);
                (v - a).Store(o + cs + x);
                (v - b).Store(o + 2 * cs + x);
                (v - avg).Store(o + 3 * cs + x);
                (v - Paeth(a, b, c)).Store(o + 4 * cs + x);
            }
            long bestSum = long.MaxValue; int best = 0;
            for (int k = 0; k < 5; k++)
            {
                byte* p = o + k * cs; int x = 0; var acc = Vector128<ulong>.Zero;
                for (; x + 16 <= stride; x += 16)
                {
                    var r = Vector128.Load(p + x);
                    acc += Sse2.SumAbsoluteDifferences(Sse2.Min(r, zero - r), zero).AsUInt64();
                }
                long sum = (long)(acc[0] + acc[1]);
                for (; x < stride; x++) sum += Math.Min(p[x], (byte)(0 - p[x]));
                if (sum < bestSum) { bestSum = sum; best = k; }
            }
            return best;
        }
    }

    static Vector128<byte> Paeth(Vector128<byte> a, Vector128<byte> b, Vector128<byte> c)
    {
        var z = Vector128<byte>.Zero;
        return Sse2.PackUnsignedSaturate(
            Half(Sse2.UnpackLow(a, z).AsInt16(), Sse2.UnpackLow(b, z).AsInt16(), Sse2.UnpackLow(c, z).AsInt16()),
            Half(Sse2.UnpackHigh(a, z).AsInt16(), Sse2.UnpackHigh(b, z).AsInt16(), Sse2.UnpackHigh(c, z).AsInt16()));
        static Vector128<short> Half(Vector128<short> a, Vector128<short> b, Vector128<short> c)
        {
            var pa = Vector128.Abs(b - c); var pb = Vector128.Abs(a - c); var pc = Vector128.Abs(a + b - c - c);
            var useA = Vector128.LessThanOrEqual(pa, pb) & Vector128.LessThanOrEqual(pa, pc);
            var bOrC = Vector128.ConditionalSelect(Vector128.LessThanOrEqual(pb, pc), b, c);
            return Vector128.ConditionalSelect(useA, a, bOrC);
        }
    }

    static bool Unfilter(byte[] d, int w, int h, int bpp)
    {
        int stride = w * bpp;
        var zero = new byte[stride];
        for (int y = 0; y < h; y++)
        {
            int at = y * (stride + 1);
            var r = d.AsSpan(at + 1, stride);
            ReadOnlySpan<byte> u = y > 0 ? d.AsSpan(at - stride, stride) : zero;
            switch (d[at])
            {
                case 0: break;
                case 1: for (int x = bpp; x < stride; x++) r[x] += r[x - bpp]; break;
                case 2: for (int x = 0; x < stride; x++) r[x] += u[x]; break;
                case 3:
                    for (int x = 0; x < bpp; x++) r[x] += (byte)(u[x] >> 1);
                    for (int x = bpp; x < stride; x++) r[x] += (byte)((r[x - bpp] + u[x]) >> 1);
                    break;
                case 4:
                    for (int x = 0; x < bpp; x++) r[x] += u[x];
                    for (int x = bpp; x < stride; x++)
                    {
                        int a = r[x - bpp], b = u[x], c = u[x - bpp];
                        int pa = Math.Abs(b - c), pb = Math.Abs(a - c), pc = Math.Abs(a + b - c - c);
                        r[x] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                    }
                    break;
                default: return false;
            }
        }
        return true;
    }

    /// <summary>Уменьшение усреднением по площади (для миниатюр и предпросмотра).</summary>
    public static Pixels Downscale(Pixels p, int maxW, int maxH)
    {
        double k = Math.Min((double)maxW / p.Width, (double)maxH / p.Height);
        if (k >= 1) return p;
        int w = Math.Max(1, (int)Math.Round(p.Width * k)), h = Math.Max(1, (int)Math.Round(p.Height * k));
        var o = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            int y0 = (int)((long)y * p.Height / h), y1 = Math.Max(y0 + 1, (int)((long)(y + 1) * p.Height / h));
            for (int x = 0; x < w; x++)
            {
                int x0 = (int)((long)x * p.Width / w), x1 = Math.Max(x0 + 1, (int)((long)(x + 1) * p.Width / w));
                long b = 0, g = 0, r = 0, a = 0;
                for (int yy = y0; yy < y1; yy++)
                {
                    var row = p.Bgra.AsSpan((yy * p.Width + x0) * 4, (x1 - x0) * 4);
                    for (int i = 0; i < row.Length; i += 4) { int al = row[i + 3]; b += row[i] * al; g += row[i + 1] * al; r += row[i + 2] * al; a += al; }
                }
                int t = (y * w + x) * 4;
                if (a == 0) continue;
                o[t] = (byte)(b / a); o[t + 1] = (byte)(g / a); o[t + 2] = (byte)(r / a); o[t + 3] = (byte)(a / ((y1 - y0) * (x1 - x0)));
            }
        });
        return new(w, h, o, p.Alpha);
    }
}
