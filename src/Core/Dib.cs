using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace FastClip;

/// <summary>CF_DIB / CF_DIBV5 в точки и обратно. Данным из буфера не доверяем: каждая граница проверяется.</summary>
public static class Dib
{
    static int I(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadInt32LittleEndian(d[at..]);
    static uint U(ReadOnlySpan<byte> d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d[at..]);

    /// <summary>null: формат не поддержан или данные повреждены.</summary>
    public static Pixels? Parse(ReadOnlySpan<byte> d)
    {
        if (d.Length < 40) return null;
        int hdr = I(d, 0), w = I(d, 4), hRaw = I(d, 8), bpp = BinaryPrimitives.ReadUInt16LittleEndian(d[14..]), comp = I(d, 16);
        uint used = U(d, 32);
        if (hdr is not (40 or 52 or 56 or 108 or 124) || d.Length < hdr) return null;
        if (bpp is not (1 or 4 or 8 or 16 or 24 or 32) || comp is not (0 or 3 or 6) || used > 256 && bpp <= 8 || used > 65536) return null;
        if (w <= 0 || hRaw == 0 || hRaw == int.MinValue) return null;
        int h = Math.Abs(hRaw);
        if ((long)w * h > 500_000_000) return null;

        int masksAfter = hdr == 40 ? comp switch { 3 => 12, 6 => 16, _ => 0 } : 0;
        int colors = bpp <= 8 ? (int)(used != 0 ? used : 1u << bpp) : (int)used;
        long offset = hdr + masksAfter + 4L * colors, stride = ((long)w * bpp + 31) / 32 * 4, need = stride * h;
        // Windows иногда повторяет 12 байт масок после заголовка V5: без поправки картинка уезжает на 3 точки
        if (hdr >= 108 && comp == 3 && d.Length >= offset + 12 + need && d.Slice((int)offset, 12).SequenceEqual(d.Slice(40, 12))) offset += 12;
        if (offset + need > d.Length) return null;

        uint mr = 0, mg = 0, mb = 0, ma = 0;
        if (comp is 3 or 6)
        {
            if (d.Length < 52) return null;
            mr = U(d, 40); mg = U(d, 44); mb = U(d, 48);
            if (hdr >= 56 || comp == 6) ma = U(d, 52);
        }
        else if (bpp == 16) { mr = 0x7C00; mg = 0x3E0; mb = 0x1F; }
        else if (bpp == 32) { mr = 0xFF0000; mg = 0xFF00; mb = 0xFF; ma = hdr >= 108 ? U(d, 52) : 0; }

        var o = new byte[checked(w * h * 4)];
        var body = d.Slice((int)offset, (int)need);
        var pal = d.Slice(hdr + masksAfter, 4 * colors);
        bool straight32 = bpp == 32 && mr == 0xFF0000 && mg == 0xFF00 && mb == 0xFF;
        for (int y = 0; y < h; y++)
        {
            var s = body.Slice((int)((hRaw > 0 ? h - 1 - y : y) * stride), (int)stride);
            var t = o.AsSpan(y * w * 4, w * 4);
            if (straight32) { s[..t.Length].CopyTo(t); continue; }
            for (int x = 0; x < w; x++)
            {
                int k = x * 4;
                if (bpp == 24) { t[k] = s[x * 3]; t[k + 1] = s[x * 3 + 1]; t[k + 2] = s[x * 3 + 2]; t[k + 3] = 255; continue; }
                if (bpp <= 8)
                {
                    int bit = x * bpp, ix = s[bit >> 3] >> (8 - bpp - (bit & 7)) & ((1 << bpp) - 1);
                    if (ix < colors) { t[k] = pal[ix * 4]; t[k + 1] = pal[ix * 4 + 1]; t[k + 2] = pal[ix * 4 + 2]; }
                    t[k + 3] = 255; continue;
                }
                uint v = bpp == 16 ? BinaryPrimitives.ReadUInt16LittleEndian(s[(x * 2)..]) : U(s, x * 4);
                t[k] = Ch(v, mb); t[k + 1] = Ch(v, mg); t[k + 2] = Ch(v, mr); t[k + 3] = ma == 0 ? (byte)0 : Ch(v, ma);
            }
        }
        bool alpha = bpp is 16 or 32 && NormalizeAlpha(o, explicitMask: hdr >= 56 && ma != 0);
        if (!alpha) Opaque(o);
        return new(w, h, o, alpha);
    }

    static byte Ch(uint v, uint mask)
    {
        if (mask == 0) return 0;
        int sh = System.Numerics.BitOperations.TrailingZeroCount(mask);
        uint max = mask >> sh;
        return (byte)(((ulong)((v & mask) >> sh) * 255 + max / 2) / max);
    }

    /// <summary>Есть ли настоящая прозрачность. В CF_DIB четвёртый байт часто мусор, при альфе цвета умножены на неё.</summary>
    static bool NormalizeAlpha(byte[] o, bool explicitMask)
    {
        var (all0, all255) = AlphaRange(o);
        if (all0 || all255) return false;
        if (explicitMask) return true;         // CF_DIBV5 с маской: прямая альфа
        for (int i = 0; i < o.Length; i += 4)
        {
            byte a = o[i + 3];
            if (o[i] > a || o[i + 1] > a || o[i + 2] > a) return false; // цвет больше альфы: это не альфа
        }
        for (int i = 0; i < o.Length; i += 4)
        {
            int a = o[i + 3];
            if (a is 0 or 255) continue;
            for (int c = 0; c < 3; c++) o[i + c] = (byte)Math.Min(255, (o[i + c] * 255 + a / 2) / a);
        }
        return true;
    }

    static void Opaque(byte[] o)
    {
        var u = MemoryMarshal.Cast<byte, uint>(o.AsSpan());
        var v = MemoryMarshal.Cast<uint, Vector<uint>>(u);
        var a = new Vector<uint>(0xFF000000);
        for (int i = 0; i < v.Length; i++) v[i] |= a;
        for (int i = v.Length * Vector<uint>.Count; i < u.Length; i++) u[i] |= 0xFF000000;
    }

    /// <summary>Все ли точки полностью прозрачны и все ли непрозрачны.</summary>
    public static (bool all0, bool all255) AlphaRange(ReadOnlySpan<byte> bgra)
    {
        var u = MemoryMarshal.Cast<byte, uint>(bgra);
        var v = MemoryMarshal.Cast<uint, Vector<uint>>(u);
        Vector<uint> and = Vector<uint>.AllBitsSet, or = Vector<uint>.Zero;
        foreach (var x in v) { and &= x; or |= x; }
        uint a = uint.MaxValue, b = 0;
        for (int i = 0; i < Vector<uint>.Count; i++) { a &= and[i]; b |= or[i]; }
        foreach (uint x in u[(v.Length * Vector<uint>.Count)..]) { a &= x; b |= x; }
        return (b >> 24 == 0, a >> 24 == 255);
    }

    /// <summary>CF_DIB 32 бита (или CF_DIBV5 с прямой альфой) для записи в буфер.</summary>
    public static byte[] Build(Pixels p, bool v5)
    {
        int hdr = v5 ? 124 : 40, stride = p.Width * 4;
        var o = new byte[checked(hdr + stride * p.Height)];
        void W(int at, int v) => BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(at), v);
        W(0, hdr); W(4, p.Width); W(8, p.Height); W(12, 1 | 32 << 16); W(16, v5 ? 3 : 0); W(20, stride * p.Height);
        if (v5) { W(40, 0xFF0000); W(44, 0xFF00); W(48, 0xFF); W(52, unchecked((int)0xFF000000)); W(56, 0x73524742 /* sRGB */); W(108, 4); }
        for (int y = 0; y < p.Height; y++) p.Bgra.AsSpan(y * stride, stride).CopyTo(o.AsSpan(hdr + (p.Height - 1 - y) * stride));
        return o;
    }
}
