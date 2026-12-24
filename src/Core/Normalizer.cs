using System.Buffers.Binary;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace FastClip;

/// <summary>Превращает сырые форматы буфера в запись: выбирает главное, отбрасывает дубли, считает хэш.</summary>
public static partial class Normalizer
{
    const int PreviewChars = 300, SearchChars = 2_000_000;

    /// <summary>null: сохранять нечего (пустой буфер или неизвестные форматы).</summary>
    public static NewClip? Make(RawClip r)
    {
        var f = r.Formats;
        NewClip? c = null;
        if (f.TryGetValue("CF_HDROP", out var drop) && ParseDrop(drop) is { Count: > 0 } files) c = MakeFiles(files);
        if (c is null && f.TryGetValue("CF_UNICODETEXT", out var ut))
        {
            string s = Utf16(ut);
            if (HasVisible(s)) c = MakeText(s, f);
        }
        if (c is null || c.Kind == ClipKind.Files)
        {
            var img = ReadImage(f, out var original, out var originalPart);
            if (img is not null)
            {
                if (c is null) c = MakeImage(img, r);
                else { c.Width = img.Width; c.Height = img.Height; c.Color = Average(img); }
                if (originalPart == Part.Jpeg) c.Parts.Add((Part.Jpeg, original!));
                else { c.Pixels = img; c.OriginalPng = original; }
            }
            else if (c is null && (f.GetValueOrDefault("CF_DIBV5") ?? f.GetValueOrDefault("CF_DIB")) is { } raw)
            {
                // формат картинки не разобран: байты сохраняем как есть, запись помечаем
                c = new() { Kind = ClipKind.Image, Hash = Hash('R', raw), Preview = "Картинка в неизвестном формате", Flags = ClipFlags.Partial, Size = raw.Length };
                c.Parts.Add((Part.Raw, raw));
            }
        }
        if (c is null && (f.ContainsKey("HTML Format") || f.ContainsKey("Rich Text Format")))
        {
            string s = f.TryGetValue("HTML Format", out var h) ? HtmlToText(h) : RtfToText(f["Rich Text Format"]);
            if (HasVisible(s)) c = MakeText(s, f);
        }
        if (c is null) return null;

        c.Time = r.Time; c.AppPath = r.AppPath; c.Title = Clean(r.Title, 200);
        c.Url = r.Url.Length > 0 ? r.Url : f.TryGetValue("HTML Format", out var hf) ? SourceUrl(hf) : "";
        if (r.Partial) c.Flags |= ClipFlags.Partial;
        c.SearchText = (c.Kind == ClipKind.Image ? c.Title : c.SearchText) + "\n" + c.Url;
        return c;
    }

    static NewClip MakeText(string s, Dictionary<string, byte[]> f)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(s);
        bool link = s.Length < 4000 && LinkRx().IsMatch(s);
        var c = new NewClip
        {
            Kind = link ? ClipKind.Link : ClipKind.Text, Hash = Hash('T', utf8), Preview = Clean(s, PreviewChars),
            Size = s.Length, SearchText = s.Length > SearchChars ? s[..SearchChars] : s
        };
        if (c.Preview == s) c.Flags |= ClipFlags.Whole; else c.Parts.Add((Part.Text, utf8)); // короткий текст живёт прямо в строке списка
        // у голой ссылки оформление ничего не добавляет
        if (!link && f.TryGetValue("HTML Format", out var h) && h.Length > 0) { c.Parts.Add((Part.Html, TrimNul(h))); c.Flags |= ClipFlags.Html; }
        if (!link && f.TryGetValue("Rich Text Format", out var rtf) && rtf.Length > 0) { c.Parts.Add((Part.Rtf, TrimNul(rtf))); c.Flags |= ClipFlags.Rtf; }
        return c;
    }

    static NewClip MakeFiles(List<string> files)
    {
        string all = string.Join('\n', files);
        var c = new NewClip
        {
            Kind = ClipKind.Files, Hash = Hash('F', Encoding.UTF8.GetBytes(all)), Size = files.Count, SearchText = all,
            Preview = Clean(string.Join(", ", files.Take(20).Select(p => Path.GetFileName(p.TrimEnd('\\')) is { Length: > 0 } n ? n : p)), PreviewChars)
        };
        c.Parts.Add((Part.Files, Encoding.UTF8.GetBytes(all)));
        return c;
    }

    static NewClip MakeImage(Pixels p, RawClip r)
    {
        // Куски по 1 МБ считаются на всех ядрах: одним потоком 4K занимал бы дольше, чем всё остальное вместе
        const int chunk = 1 << 20;
        int n = (int)(((long)p.Bgra.Length + chunk - 1) / chunk);
        var all = new byte[10 + 32 * n];
        Head(p, 'J').CopyTo(all, 0);
        Parallel.For(0, n, i => SHA256.HashData(p.Bgra.AsSpan(i * chunk, Math.Min(chunk, p.Bgra.Length - i * chunk)), all.AsSpan(10 + 32 * i, 32)));
        return new()
        {
            Kind = ClipKind.Image, Hash = SHA256.HashData(all)[..16], Preview = $"{p.Width}×{p.Height}", Size = (long)p.Width * p.Height,
            Width = p.Width, Height = p.Height, Color = Average(p), Flags = p.Alpha ? ClipFlags.Alpha : 0
        };
    }

    static byte[] Head(Pixels p, char kind)
    {
        var head = new byte[10];
        head[0] = (byte)kind; head[1] = p.Alpha ? (byte)1 : (byte)0;
        BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(2), p.Width); BinaryPrimitives.WriteInt32LittleEndian(head.AsSpan(6), p.Height);
        return head;
    }

    /// <summary>Хэш картинки, каким его считала версия 1.0.0: одним потоком по всем точкам.</summary>
    public static byte[] OldImageHash(Pixels p)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData(Head(p, 'I')); h.AppendData(p.Bgra);
        return h.GetHashAndReset()[..16];
    }

    static Pixels? ReadImage(Dictionary<string, byte[]> f, out byte[]? original, out Part part)
    {
        original = null; part = Part.Image;
        Pixels? p = null;
        if (f.TryGetValue("PNG", out var png) && IsPng(png) && (p = Wic.Decode(png)) is not null) { original = png; part = Part.Png; }
        p ??= f.TryGetValue("CF_DIBV5", out var v5) ? Dib.Parse(v5) : null;
        p ??= f.TryGetValue("CF_DIB", out var dib) ? Dib.Parse(dib) : null;
        // Исходный JPEG в разы меньше точек. Берём его, только если это та же картинка, а не чья-то пережатая копия.
        foreach (var name in (ReadOnlySpan<string>)["JFIF", "JPEG"])
            if (f.TryGetValue(name, out var j) && Wic.Decode(j) is { } jp && (p is null || Same(p, jp))) { original = j; part = Part.Jpeg; return jp; }
        return p;
    }

    static bool Same(Pixels a, Pixels b)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Alpha) return false;
        long d = 0; int step = Math.Max(1, a.Bgra.Length / 4 / 200_000) * 4, n = 0;
        for (int i = 0; i < a.Bgra.Length; i += step, n += 3)
            d += Math.Abs(a.Bgra[i] - b.Bgra[i]) + Math.Abs(a.Bgra[i + 1] - b.Bgra[i + 1]) + Math.Abs(a.Bgra[i + 2] - b.Bgra[i + 2]);
        return d <= n; // в среднем не больше единицы на канал
    }

    static int Average(Pixels p)
    {
        long b = 0, g = 0, r = 0; int n = 0, step = Math.Max(1, p.Bgra.Length / 4 / 10_000) * 4;
        for (int i = 0; i < p.Bgra.Length; i += step, n++) { b += p.Bgra[i]; g += p.Bgra[i + 1]; r += p.Bgra[i + 2]; }
        return (int)(r / n << 16 | g / n << 8 | b / n);
    }

    static byte[] Hash(char kind, ReadOnlySpan<byte> d)
    {
        using var h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        h.AppendData([(byte)kind]); h.AppendData(d);
        return h.GetHashAndReset()[..16];
    }

    public static string Utf16(ReadOnlySpan<byte> d)
    {
        var s = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(d);
        int z = s.IndexOf('\0');
        return new string(z >= 0 ? s[..z] : s);
    }

    static byte[] TrimNul(byte[] d) { int n = d.Length; while (n > 0 && d[n - 1] == 0) n--; return n == d.Length ? d : d[..n]; }
    static bool IsPng(ReadOnlySpan<byte> d) => d.Length > 33 && d[..8].SequenceEqual((ReadOnlySpan<byte>)[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

    /// <summary>16 бит на канал, анимация или цветовой профиль: при пересжатии пропали бы.</summary>
    public static bool PngNeedsOriginal(ReadOnlySpan<byte> d)
    {
        if (d[24] == 16) return true;
        for (long p = 8; p + 12 <= d.Length;)
        {
            var type = d.Slice((int)p + 4, 4);
            if (type.SequenceEqual("acTL"u8) || type.SequenceEqual("iCCP"u8)) return true;
            if (type.SequenceEqual("IDAT"u8)) return false;
            p += 12L + BinaryPrimitives.ReadUInt32BigEndian(d[(int)p..]);
        }
        return false;
    }

    static bool HasVisible(string s) { foreach (char ch in s) if (!char.IsWhiteSpace(ch) && ch != '\u200B' && ch != '\uFEFF') return true; return false; }

    /// <summary>Строка для списка: пробелы и переводы строк схлопнуты, длина ограничена.</summary>
    public static string Clean(string s, int max)
    {
        var sb = new StringBuilder(Math.Min(s.Length, max));
        bool sp = false;
        foreach (char ch in s)
        {
            if (char.IsWhiteSpace(ch) || char.IsControl(ch)) { sp = sb.Length > 0; continue; }
            if (sp) { sb.Append(' '); sp = false; }
            sb.Append(ch);
            if (sb.Length >= max) break;
        }
        if (sb.Length > 0 && char.IsHighSurrogate(sb[^1])) sb.Length--;
        return sb.ToString();
    }

    static List<string> ParseDrop(ReadOnlySpan<byte> d)
    {
        var l = new List<string>();
        if (d.Length < 20) return l;
        int at = BinaryPrimitives.ReadInt32LittleEndian(d);
        bool wide = BinaryPrimitives.ReadInt32LittleEndian(d[16..]) != 0;
        if (at < 20 || at >= d.Length) return l;
        string all = wide ? new string(System.Runtime.InteropServices.MemoryMarshal.Cast<byte, char>(d[at..])) : Encoding.Latin1.GetString(d[at..]);
        foreach (var s in all.Split('\0')) { if (s.Length == 0) break; l.Add(s); }
        return l;
    }

    // --- HTML Format: заголовок ASCII со смещениями в байтах, дальше UTF-8 ---
    static string Header(ReadOnlySpan<byte> h, string key)
    {
        string head = Encoding.UTF8.GetString(h[..Math.Min(h.Length, 4096)]);
        int i = head.IndexOf(key + ":", StringComparison.Ordinal);
        if (i < 0) return "";
        i += key.Length + 1;
        int e = head.AsSpan(i).IndexOfAny('\r', '\n');
        return e < 0 ? "" : head.Substring(i, e).Trim();
    }

    static string SourceUrl(byte[] h) { var u = Header(h, "SourceURL"); return u.StartsWith("http", StringComparison.OrdinalIgnoreCase) && u.Length < 2000 ? u : ""; }

    public static string HtmlFragment(byte[] h)
    {
        int a = int.TryParse(Header(h, "StartFragment"), out var x) ? x : -1, b = int.TryParse(Header(h, "EndFragment"), out var y) ? y : -1;
        return a >= 0 && b > a && b <= h.Length ? Encoding.UTF8.GetString(h, a, b - a) : Encoding.UTF8.GetString(h);
    }

    static string HtmlToText(byte[] h)
    {
        string s = HtmlFragment(h);
        s = DropRx().Replace(s, "");
        s = BreakRx().Replace(s, "\n");
        return WebUtility.HtmlDecode(TagRx().Replace(s, "")).Trim();
    }

    static string RtfToText(byte[] rtf)
    {
        var s = Encoding.Latin1.GetString(rtf); var sb = new StringBuilder(); int depth = 0, skip = int.MaxValue;
        for (int i = 0; i < s.Length; i++)
        {
            char ch = s[i];
            if (ch == '{') { depth++; if (i + 1 < s.Length && (s.AsSpan(i + 1).StartsWith("\\*") || s.AsSpan(i + 1).StartsWith("\\fonttbl") || s.AsSpan(i + 1).StartsWith("\\colortbl") || s.AsSpan(i + 1).StartsWith("\\stylesheet") || s.AsSpan(i + 1).StartsWith("\\info") || s.AsSpan(i + 1).StartsWith("\\pict"))) skip = Math.Min(skip, depth); continue; }
            if (ch == '}') { if (depth == skip) skip = int.MaxValue; depth--; continue; }
            bool vis = depth < skip;
            if (ch != '\\') { if (vis && ch is not ('\r' or '\n')) sb.Append(ch); continue; }
            var m = RtfWord().Match(s, i);
            if (!m.Success) { i++; if (vis && i < s.Length) sb.Append(s[i]); continue; }
            string w = m.Groups[1].Value; int arg = int.TryParse(m.Groups[2].Value, out var v) ? v : 0;
            i = m.Index + m.Length - 1;
            if (!vis) continue;
            if (w is "par" or "line") sb.Append('\n');
            else if (w == "tab") sb.Append('\t');
            else if (w == "u") { sb.Append((char)(short)arg); if (i + 1 < s.Length && s[i + 1] is not ('\\' or '{' or '}')) i++; }
        }
        return sb.ToString().Trim();
    }

    [GeneratedRegex(@"^\s*(https?|ftp)://[^\s]+\s*$", RegexOptions.IgnoreCase)] private static partial Regex LinkRx();
    [GeneratedRegex(@"<(script|style|head)\b.*?</\1>|<!--.*?-->", RegexOptions.IgnoreCase | RegexOptions.Singleline)] private static partial Regex DropRx();
    [GeneratedRegex(@"<(br|/p|/div|/li|/tr|/h[1-6])\b[^>]*>", RegexOptions.IgnoreCase)] private static partial Regex BreakRx();
    [GeneratedRegex(@"<[^>]+>")] private static partial Regex TagRx();
    [GeneratedRegex(@"\G\\([a-z]+)(-?\d+)? ?")] private static partial Regex RtfWord();
}
