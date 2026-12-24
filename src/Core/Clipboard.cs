using static FastClip.Win32;

namespace FastClip;

/// <summary>Чтение и запись системного буфера обмена прямыми вызовами Win32.</summary>
public static unsafe class Clipboard
{
    const uint CF_DIB = 8, CF_UNICODETEXT = 13, CF_HDROP = 15, CF_LOCALE = 16, CF_DIBV5 = 17;
    static readonly uint Html = RegisterClipboardFormatW("HTML Format"), Rtf = RegisterClipboardFormatW("Rich Text Format"),
        Png = RegisterClipboardFormatW("PNG"), Jfif = RegisterClipboardFormatW("JFIF"), Jpeg = RegisterClipboardFormatW("JPEG"),
        Excel = RegisterClipboardFormatW("XML Spreadsheet"), DropEffect = RegisterClipboardFormatW("Preferred DropEffect"),
        Exclude = RegisterClipboardFormatW("ExcludeClipboardContentFromMonitorProcessing"), Ignore = RegisterClipboardFormatW("Clipboard Viewer Ignore"),
        History = RegisterClipboardFormatW("CanIncludeInClipboardHistory"), Cloud = RegisterClipboardFormatW("CanUploadToCloudClipboard"),
        DataObject = RegisterClipboardFormatW("DataObject");
    public static readonly uint Own = RegisterClipboardFormatW("FastClip.Clip");

    /// <summary>Later: программа ещё дописывает буфер, прочитать чуть позже.</summary>
    public enum Result { Saved, Empty, OwnWrite, Excluded, Unsupported, Busy, Later }

    /// <summary>Дешёвая проверка без открытия буфера: пароли и всё, что просили не запоминать.</summary>
    static bool IsExcluded() => IsClipboardFormatAvailable(Exclude) || IsClipboardFormatAvailable(Ignore);

    static bool Open(nint hwnd, Func<bool>? giveUp = null)
    {
        for (int wait = 5, total = 0; ; total += wait, wait = Math.Min(wait * 2, total < 1000 ? 20 : 500)) // первую секунду часто: буфер обычно занят лишь на миг
        {
            if (OpenClipboard(hwnd)) return true;
            if (total > 10_000 || giveUp?.Invoke() == true) return false;
            Thread.Sleep(wait);
        }
    }

    static byte[]? Get(uint f)
    {
        nint h = GetClipboardData(f);
        if (h == 0) return null;
        void* p = GlobalLock(h);
        if (p == null) return null;
        try { nuint n = GlobalSize(h); return n is 0 or > (1u << 30) ? null : new ReadOnlySpan<byte>(p, (int)n).ToArray(); }
        finally { GlobalUnlock(h); }
    }

    /// <summary>OLE кладёт сюда окно, которое выдаст данные по запросу. Ноль: данные уже целиком в буфере.</summary>
    static bool IsPromise() => IsClipboardFormatAvailable(DataObject) && Get(DataObject) is { } d && d.AsSpan(0, Math.Min(d.Length, sizeof(nint))).ContainsAnyExcept((byte)0);

    /// <summary>Копирует нужные форматы. Разбор и сжатие — потом, когда буфер уже отпущен. force: больше не ждать, что программа допишет буфер.</summary>
    public static Result Read(RawClip r, out uint sequence, bool force = false)
    {
        sequence = GetClipboardSequenceNumber();
        if (CountClipboardFormats() == 0) return Result.Empty;
        if (IsClipboardFormatAvailable(Own)) return Result.OwnWrite;
        if (IsExcluded()) return Result.Excluded;
        // Пока мы ждём отложенные данные от зависшей программы, буфер заперт для всех. Поэтому сначала проверяем владельца
        nint owner = GetClipboardOwner();
        // Программы на .NET (ShareX до перехода на Avalonia) пишут через OLE в два шага: сначала обещание, потом сами данные, и всё это время
        // не отвечают. Если открыть буфер между шагами, они заснут на 100 мс, а мы будем ждать их. Готовые данные владельца не требуют
        bool ole = owner != 0 && ClassName(owner) == "CLIPBRDWNDCLASS";
        bool silent = owner != 0 && SendMessageTimeoutW(owner, 0, 0, 0, 2 /* ABORTIFHUNG */, ole ? 20u : 250u, out _) == 0;
        if (silent && !ole && IsHungAppWindow(owner)) return Result.Busy;
        uint start = sequence;
        if (!Open(0, () => GetClipboardSequenceNumber() != start)) return Result.Busy;
        try
        {
            if (IsClipboardFormatAvailable(Own)) return Result.OwnWrite;
            if (IsExcluded()) return Result.Excluded;
            if (silent && ole && IsPromise()) { if (!force) return Result.Later; if (IsHungAppWindow(owner)) return Result.Busy; }
            if (IsClipboardFormatAvailable(History) && Get(History) is { Length: >= 4 } hist && BitConverter.ToInt32(hist) == 0) return Result.Excluded;

            long t0 = Environment.TickCount64;
            void Take(uint f, string name, bool optional = false)
            {
                if (!IsClipboardFormatAvailable(f)) return;
                if (optional && Environment.TickCount64 - t0 > 2000) { r.Partial = true; return; } // медленный владелец: не держим буфер
                if (Get(f) is { } d) r.Formats[name] = d; else r.Partial = true;
            }

            bool files = IsClipboardFormatAvailable(CF_HDROP);
            if (files) Take(CF_HDROP, "CF_HDROP");
            Take(CF_UNICODETEXT, "CF_UNICODETEXT");
            bool text = !files && r.Formats.TryGetValue("CF_UNICODETEXT", out var ut) && !string.IsNullOrWhiteSpace(Normalizer.Utf16(ut));
            if (!files) Take(Html, "HTML Format", optional: text);
            if (!files && !IsClipboardFormatAvailable(Excel)) Take(Rtf, "Rich Text Format", optional: text); // RTF из Excel строится десятки секунд
            if (!text)
            {
                Take(Png, "PNG");
                if (!r.Formats.ContainsKey("PNG") || !IsPngUseful(r.Formats["PNG"]))
                {
                    // Первым в перечислении стоит формат, который положила программа; остальные достраивает Windows
                    uint native = 0;
                    for (uint f = EnumClipboardFormats(0); f != 0; f = EnumClipboardFormats(f)) if (f is CF_DIB or CF_DIBV5 or 2) { native = f; break; }
                    if (native == CF_DIBV5) Take(CF_DIBV5, "CF_DIBV5"); else if (native != 0) Take(CF_DIB, "CF_DIB");
                }
                Take(Jfif, "JFIF", optional: true);
                if (!r.Formats.ContainsKey("JFIF")) Take(Jpeg, "JPEG", optional: true);
            }
            sequence = GetClipboardSequenceNumber(); // отложенные форматы сами увеличивают номер, это не новое копирование
            return r.Formats.Count > 0 ? Result.Saved : Result.Unsupported;
        }
        finally { CloseClipboard(); }
    }

    static bool IsPngUseful(byte[] d) => d.Length > 33 && d[1] == 'P' && d[2] == 'N' && d[3] == 'G';

    /// <summary>Кто скопировал: программа и заголовок её окна.</summary>
    public static (string path, string title) Source(nint foreground)
    {
        nint owner = GetClipboardOwner();
        uint pid = 0, fg = 0;
        if (owner != 0) GetWindowThreadProcessId(owner, out pid);
        if (foreground != 0) GetWindowThreadProcessId(foreground, out fg);
        if (pid == 0) pid = fg;
        string path = ProcessPath(pid);
        // у приложений из Магазина владелец — служебный процесс, у браузеров окно и владелец разные: сверяем по файлу
        bool same = fg == pid || fg != 0 && path.Length > 0 && ProcessPath(fg).Equals(path, StringComparison.OrdinalIgnoreCase);
        return (path, same ? WindowText(foreground) : "");
    }

    /// <summary>Снимок ShareX или наш длинный: заголовок снятого окна. Сама программа окна не показывает, а картинки ищутся только по заголовку.</summary>
    public static string ShotTitle(RawClip r, nint foreground) =>
        Path.GetFileName(r.AppPath).ToLowerInvariant() is "sharex.exe" or "fastclip.exe" && foreground != 0
        && !r.Formats.ContainsKey("CF_UNICODETEXT") && !r.Formats.ContainsKey("CF_HDROP") ? WindowText(foreground) : "";

    // ---------- запись ----------

    public static bool Write(nint hwnd, long clipId, IReadOnlyList<(uint format, byte[] data)> items, bool own = true)
    {
        var all = new List<(uint f, nint h)>();
        void Add(uint f, ReadOnlySpan<byte> d)
        {
            nint h = GlobalAlloc(2 /* MOVEABLE */, (nuint)Math.Max(1, d.Length));
            if (h == 0) throw new OutOfMemoryException();
            d.CopyTo(new Span<byte>(GlobalLock(h), d.Length)); GlobalUnlock(h);
            all.Add((f, h));
        }
        int done = 0; bool opened = false;
        try
        {
            foreach (var (f, d) in items) Add(f, d);
            if (own) { Add(Own, BitConverter.GetBytes(clipId)); Add(History, [0, 0, 0, 0]); Add(Cloud, [0, 0, 0, 0]); } // старые записи не засоряют Win+V и не уходят в облако
            int tries = 0;
            while (!(opened = OpenClipboard(hwnd))) { if (++tries > 40) return false; Thread.Sleep(20); }
            if (!EmptyClipboard()) return false;
            for (; done < all.Count; done++) if (SetClipboardData(all[done].f, all[done].h) == 0) return false;
            return true;
        }
        finally
        {
            if (opened) CloseClipboard();
            for (int i = done; i < all.Count; i++) GlobalFree(all[i].h); // принятые блоки уже принадлежат Windows
        }
    }

    public static List<(uint, byte[])> TextFormats(string t)
    {
        var l = new List<(uint, byte[])> { (CF_UNICODETEXT, System.Text.Encoding.Unicode.GetBytes(t + '\0')) };
        // без локали старые программы под английской раскладкой вставляют кириллицу вопросами
        if (t.AsSpan().IndexOfAnyInRange('\u0400', '\u04FF') >= 0) l.Add((CF_LOCALE, BitConverter.GetBytes(0x0419)));
        return l;
    }

    /// <summary>Готовит форматы записи для вставки.</summary>
    public static List<(uint, byte[])> Formats(Store s, ClipRow row, bool plain)
    {
        var l = new List<(uint, byte[])>();
        void Text(string t) => l.AddRange(TextFormats(t));
        switch (row.Kind)
        {
            case ClipKind.Image:
                if (s.ReadImage(row.Id) is not { } p) break;
                if (p.Alpha) { l.Add((Png, s.Read(row.Id, Part.Png) ?? Wic.Encode(p, false))); l.Add((CF_DIBV5, Dib.Build(p, true))); }
                else { l.Add((CF_DIB, Dib.Build(p, false))); if (s.Read(row.Id, Part.Jpeg) is { } j) l.Add((Jfif, j)); }
                break;
            case ClipKind.Files:
                string files = s.ReadText(row.Id);
                if (plain) { Text(files.Replace("\n", "\r\n")); break; }
                l.Add((CF_HDROP, [20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. System.Text.Encoding.Unicode.GetBytes(files.Replace('\n', '\0') + "\0\0")]));
                l.Add((DropEffect, [1, 0, 0, 0])); // всегда «копировать»: старое «вырезать» унесло бы файлы
                break;
            default:
                if (!plain)
                {
                    if (s.Read(row.Id, Part.Html) is { } h) l.Add((Html, [.. h, 0]));
                    if (s.Read(row.Id, Part.Rtf) is { } r) l.Add((Rtf, [.. r, 0]));
                }
                Text(s.ReadText(row.Id));
                break;
        }
        return l;
    }
}
