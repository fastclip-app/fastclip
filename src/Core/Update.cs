using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace FastClip;

/// <summary>
/// Обновление из выпусков на GitHub. О себе программа не сообщает ничего: запрашивает номер последней версии и скачивает файл.
/// Номер берётся из адреса, куда ведёт /releases/latest: не нужны ни разбор JSON, ни ключ, и нет предела запросов.
/// </summary>
public static class Update
{
    public const string Home = "https://github.com/fastclip-app/fastclip/releases";
    const long MaxFile = 300L << 20;

    public static Version Of(System.Reflection.Assembly a) { var v = a.GetName().Version ?? new(0, 0); return new(v.Major, v.Minor, Math.Max(0, v.Build)); }

    /// <summary>«v1.2.3» → 1.2.3. Всё остальное (пробные выпуски, пустая страница) — null.</summary>
    public static Version? Parse(string? tag) => tag is not null && System.Text.RegularExpressions.Regex.Match(tag, @"^v?(\d{1,5})\.(\d{1,5})\.(\d{1,5})$") is { Success: true } m ? new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value)) : null;

    public static Version? Latest(string home)
    {
        int code = Http.Get(home + "/latest", false, null, out string where);
        return code is >= 300 and < 400 && where.Contains("/tag/") ? Parse(where[(where.LastIndexOf('/') + 1)..]) : code == 404 ? null : throw new IOException($"сервер ответил {code}");
    }

    /// <summary>Строка SHA256.txt: «сумма  имя».</summary>
    public static byte[]? HashFor(string sums, string name)
    {
        foreach (var line in sums.Split('\n')) if (line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries) is [{ Length: 64 } h, var n] && n == name) try { return Convert.FromHexString(h); } catch (FormatException) { }
        return null;
    }

    /// <summary>Скачивает файл выпуска в папку и сверяет контрольную сумму. Файл с другой суммой удаляется.</summary>
    public static string Fetch(string home, Version v, string name, string dir)
    {
        string from = $"{home}/download/v{v}/"; var sums = new MemoryStream();
        if (Http.Get(from + "SHA256.txt", true, b => { if (sums.Length > 65536) throw new InvalidDataException("SHA256.txt слишком большой"); sums.Write(b); }, out _) != 200) throw new IOException("у выпуска нет SHA256.txt");
        byte[] want = HashFor(Encoding.ASCII.GetString(sums.ToArray()), name) ?? throw new InvalidDataException($"в SHA256.txt нет {name}");
        string path = Path.Combine(dir, name); using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); long n = 0; int code; bool ok = false;
        try
        {
            using (var f = File.Create(path)) code = Http.Get(from + name, true, b => { if ((n += b.Length) > MaxFile) throw new InvalidDataException("файл слишком большой"); hash.AppendData(b); f.Write(b); }, out _);
            if (code != 200) throw new IOException($"{name}: сервер ответил {code}");
            if (!CryptographicOperations.FixedTimeEquals(hash.GetHashAndReset(), want)) throw new InvalidDataException($"{name}: контрольная сумма не совпала");
            ok = true; return path;
        }
        finally { if (!ok) File.Delete(path); }
    }

    /// <summary>Распаковывает переносную версию рядом с программой: на том же диске файлы потом переносятся мгновенно.</summary>
    public static string Unpack(string zip, string dir)
    {
        string to = Path.Combine(dir, "new"); if (Directory.Exists(to)) Directory.Delete(to, true);
        ZipFile.ExtractToDirectory(zip, to); File.Delete(zip); to = Path.Combine(to, "FastClip");
        return File.Exists(Path.Combine(to, "FastClip.exe")) && File.Exists(Path.Combine(to, "FastClip.UI.exe")) ? to : throw new InvalidDataException("в архиве нет программы");
    }

    // ---------- замена файлов ----------

    static readonly string[] Mine = ["portable.txt", "data", "update"]; // это принадлежит установленной копии, а не выпуску

    /// <summary>Меняет файлы программы на новые, прежние складывает в old. Работающий exe Windows переименовать разрешает. При ошибке всё возвращается.</summary>
    public static void Swap(string from, string target, string old, int patienceMs = 10_000)
    {
        Directory.CreateDirectory(old); var done = new List<(string name, bool had)>();
        try
        {
            foreach (string p in Directory.GetFileSystemEntries(from))
            {
                string name = Path.GetFileName(p), dst = Path.Combine(target, name); if (Mine.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                bool had = Path.Exists(dst); if (had) Move(dst, Path.Combine(old, name), patienceMs);
                done.Add((name, had)); Move(p, dst, patienceMs);
            }
        }
        catch { Undo(done, from, target, old, patienceMs); throw; }
    }

    /// <summary>Возвращает прежние файлы из old.</summary>
    public static void Back(string from, string target, string old) =>
        Undo([.. Directory.GetFileSystemEntries(target).Select(p => Path.GetFileName(p)!).Where(n => !Mine.Contains(n, StringComparer.OrdinalIgnoreCase) && (Path.Exists(Path.Combine(old, n)) || !Path.Exists(Path.Combine(from, n)))).Select(n => (n, Path.Exists(Path.Combine(old, n))))], from, target, old, 10_000);

    static void Undo(List<(string name, bool had)> done, string from, string target, string old, int ms)
    {
        foreach (var (name, had) in Enumerable.Reverse(done))
        {
            string now = Path.Combine(target, name), was = Path.Combine(old, name);
            if (!had) continue; // новый файл, которого раньше не было, прежней версии не мешает
            if (Path.Exists(now) && !Path.Exists(Path.Combine(from, name))) Move(now, Path.Combine(from, name), ms);
            if (!Path.Exists(now)) Move(was, now, ms);
        }
    }

    static void Move(string a, string b, int ms)
    {
        for (long end = Environment.TickCount64 + ms; ; Thread.Sleep(100))
            try { if (Directory.Exists(a)) Directory.Move(a, b); else File.Move(a, b); return; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && Environment.TickCount64 < end) { } // файл ещё держит закрывающаяся программа или антивирус
    }

    /// <summary>
    /// Работает копия прежней программы из папки update: дожидается выхода, меняет файлы и запускает новую версию.
    /// Если новая сразу упала или вовсе не запустилась, возвращает прежнюю: сломанный выпуск не оставит человека без истории.
    /// </summary>
    public static int Apply(string target, string from, int pid, string log, string[] args)
    {
        Log.File = log; string old = Path.Combine(target, "update", "old"), exe = Path.Combine(target, "FastClip.exe");
        Process Start() { var s = new ProcessStartInfo(exe) { UseShellExecute = false, WorkingDirectory = target }; foreach (var a in args) s.ArgumentList.Add(a); return Process.Start(s)!; }
        void Windows() { foreach (var p in Process.GetProcessesByName("FastClip.UI")) try { if (Win32.ProcessPath((uint)p.Id).StartsWith(target + "\\", StringComparison.OrdinalIgnoreCase)) { p.Kill(); p.WaitForExit(5000); } } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { } }
        try { using var p = Process.GetProcessById(pid); if (!p.WaitForExit(40_000)) { Log.Write("обновление: прежняя версия не закрылась"); return 1; } } catch (ArgumentException) { }
        Windows();
        try { Swap(from, target, old); }
        catch (Exception e) { Log.Write("обновление: файлы не заменены, осталась прежняя версия: " + e.Message); Start(); return 1; }
        try { using var now = Start(); if (!now.WaitForExit(8000) || now.ExitCode == 0) return 0; Log.Write($"обновление: новая версия закрылась с кодом 0x{now.ExitCode:X8}, возвращаю прежнюю"); }
        catch (System.ComponentModel.Win32Exception e) { Log.Write($"обновление: новая версия не запускается ({e.Message}), возвращаю прежнюю"); }
        Windows();
        try { Back(from, target, old); } catch (Exception e) { Log.Write("обновление: прежняя версия не вернулась: " + e.Message); }
        Start(); return 1;
    }
}

/// <summary>Запросы через WinHTTP: он уже есть в Windows, сам знает прокси и сертификаты. HttpClient прибавил бы к программе мегабайты.</summary>
static unsafe partial class Http
{
    const string D = "winhttp.dll";
    [LibraryImport(D, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint WinHttpOpen(string agent, uint access, string? proxy, string? bypass, uint flags);
    [LibraryImport(D, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint WinHttpConnect(nint s, string host, ushort port, uint r);
    [LibraryImport(D, SetLastError = true, StringMarshalling = StringMarshalling.Utf16)] private static partial nint WinHttpOpenRequest(nint c, string verb, string path, string? ver, string? referer, nint types, uint flags);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpSetTimeouts(nint h, int resolve, int connect, int send, int receive);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpSetOption(nint h, uint o, uint* v, uint n);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpSendRequest(nint h, nint headers, uint hn, nint body, uint bn, uint total, nuint ctx);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpReceiveResponse(nint h, nint r);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpQueryHeaders(nint h, uint what, nint name, void* buf, uint* n, nint index);
    [LibraryImport(D, SetLastError = true)] private static partial int WinHttpReadData(nint h, byte* buf, uint n, uint* read);
    [LibraryImport(D)] private static partial int WinHttpCloseHandle(nint h);

    public delegate void Chunk(ReadOnlySpan<byte> b);

    /// <summary>Возвращает код ответа. where — адрес, куда сервер перенаправляет, если follow выключен.</summary>
    public static int Get(string url, bool follow, Chunk? body, out string where)
    {
        var u = new Uri(url); nint s = 0, c = 0, r = 0; where = "";
        static nint Need(nint h, string what) => h != 0 ? h : throw new IOException($"{what}: {Say(Marshal.GetLastPInvokeError())}");
        try
        {
            s = WinHttpOpen("FastClip", 4 /* прокси как в Windows */, null, null, 0); if (s == 0) s = Need(WinHttpOpen("FastClip", 0, null, null, 0), "WinHTTP");
            WinHttpSetTimeouts(s, 15_000, 15_000, 30_000, 30_000);
            c = Need(WinHttpConnect(s, u.Host, (ushort)u.Port, 0), "соединение");
            r = Need(WinHttpOpenRequest(c, "GET", u.PathAndQuery, null, null, 0, u.Scheme == "https" ? 0x00800000u : 0), "запрос");
            if (!follow) { uint no = 2; WinHttpSetOption(r, 63 /* DISABLE_FEATURE */, &no, 4); }
            Need(WinHttpSendRequest(r, 0, 0, 0, 0, 0, 0), "нет связи"); Need(WinHttpReceiveResponse(r, 0), "нет ответа");
            uint code = 0, n = 4; Need(WinHttpQueryHeaders(r, 19 | 0x20000000, 0, &code, &n, 0), "ответ");
            char* h = stackalloc char[2048]; n = 4096; if (WinHttpQueryHeaders(r, 33 /* LOCATION */, 0, h, &n, 0) != 0) where = new string(h, 0, (int)n / 2);
            if (body is not null && code == 200)
            {
                var buf = new byte[128 << 10];
                fixed (byte* p = buf) while (true) { uint got = 0; Need(WinHttpReadData(r, p, (uint)buf.Length, &got), "загрузка прервана"); if (got == 0) break; body(buf.AsSpan(0, (int)got)); }
            }
            return (int)code;
        }
        finally { if (r != 0) WinHttpCloseHandle(r); if (c != 0) WinHttpCloseHandle(c); if (s != 0) WinHttpCloseHandle(s); }
    }

    static string Say(int e) => e switch { 12002 => "сервер не отвечает", 12007 => "адрес не найден", 12029 or 12030 => "нет связи с сервером", 12175 => "защищённое соединение не установлено", _ => $"ошибка {e}" };
}
