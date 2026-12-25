using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace FastClip;

/// <summary>
/// История на диске.
///   history.db      — строки списка, поиск, настройки, маленькие тела (до 1 КБ)
///   blobs-0001.db … — большие тела, тома примерно по 512 МБ. Заполненный том больше не растёт:
///                     копировать нужно только новый, а повреждение одного файла не задевает остальные
///   thumbs.db       — миниатюры, их всегда можно построить заново
/// Пишет один поток одного процесса. Читателей сколько угодно (WAL).
/// </summary>
public sealed class Store : IDisposable
{
    const int InlineMax = 1024, AppId = 0x46434C50;
    const long VolumeMax = 512L << 20;

    public string Dir { get; }
    public Db Main { get; }
    readonly Dictionary<int, Db> _vols = [];
    readonly Db _thumbs;
    readonly bool _ro;
    int _curVol; long _curBytes;

    public Store(string dir, bool readOnly = false)
    {
        Dir = dir; _ro = readOnly;
        if (!readOnly) Directory.CreateDirectory(dir);
        Main = new Db(Path.Combine(dir, "history.db"), readOnly);
        if (!readOnly) Init();
        long v = Main.Long("PRAGMA user_version");
        if (v > 1) throw new InvalidOperationException($"База создана более новой версией программы (формат {v})");
        _thumbs = new Db(Path.Combine(dir, "thumbs.db"), readOnly);
        if (readOnly) return;
        _thumbs.Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL; CREATE TABLE IF NOT EXISTS thumbs(blob INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        Main.Exec("CREATE TABLE IF NOT EXISTS drafts(blob INTEGER PRIMARY KEY)"); // картинки, которые ещё предстоит сжать плотно
        _curVol = (int)Math.Max(1, Main.Long("SELECT max(vol) FROM blobs"));
        _curBytes = new FileInfo(VolPath(_curVol)) is { Exists: true } fi ? fi.Length : 0;
        // Картинки до этого номера записаны со старым хэшем (см. FindOld)
        if (Get("oldhash") is { Length: > 0 } last) _oldHash = long.Parse(last); else Set("oldhash", (_oldHash = Main.Long("SELECT max(id) FROM clips")).ToString());
        FinishDeletes();
    }
    readonly long _oldHash;

    void Init()
    {
        Main.Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA cache_size=-16000; PRAGMA secure_delete=ON; PRAGMA journal_size_limit=67108864");
        if (Main.Long("PRAGMA user_version") != 0) return;
        Main.Tx(() => Main.Exec($"""
            PRAGMA application_id={AppId};
            CREATE TABLE settings(key TEXT PRIMARY KEY, value TEXT NOT NULL) WITHOUT ROWID;
            CREATE TABLE apps(id INTEGER PRIMARY KEY, exe TEXT NOT NULL UNIQUE COLLATE NOCASE, path TEXT NOT NULL, name TEXT NOT NULL, count INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE clips(
              id INTEGER PRIMARY KEY AUTOINCREMENT,  -- порядок в списке; повторное копирование даёт новый номер
              time INTEGER NOT NULL,                 -- мс UTC
              kind INTEGER NOT NULL, flags INTEGER NOT NULL, app INTEGER NOT NULL,
              copies INTEGER NOT NULL DEFAULT 1,
              deleted INTEGER NOT NULL DEFAULT 0,    -- когда удалено, мс UTC; 0 = живая
              size INTEGER NOT NULL,                 -- знаки, точки или число файлов
              width INTEGER NOT NULL, height INTEGER NOT NULL, color INTEGER NOT NULL,
              hash BLOB NOT NULL, preview TEXT NOT NULL, url TEXT NOT NULL, title TEXT NOT NULL);
            CREATE UNIQUE INDEX clips_hash ON clips(hash);
            CREATE INDEX clips_live ON clips(id) WHERE deleted=0;
            CREATE INDEX clips_kind ON clips(kind,id) WHERE deleted=0;
            CREATE INDEX clips_app ON clips(app,id) WHERE deleted=0;
            CREATE INDEX clips_pin ON clips(id) WHERE deleted=0 AND (flags&1)=1;
            CREATE INDEX clips_deleted ON clips(deleted) WHERE deleted<>0;
            CREATE TABLE parts(clip INTEGER NOT NULL, part INTEGER NOT NULL, blob INTEGER NOT NULL, PRIMARY KEY(clip,part)) WITHOUT ROWID;
            CREATE INDEX parts_blob ON parts(blob);
            CREATE TABLE blobs(
              id INTEGER PRIMARY KEY AUTOINCREMENT,
              hash BLOB NOT NULL UNIQUE,             -- SHA-256 (16 байт) хранимых байтов: и дедупликация, и проверка целостности
              vol INTEGER NOT NULL,                  -- 0 = лежит здесь в data, иначе номер тома
              codec INTEGER NOT NULL,                -- 0 = как есть, 1 = Brotli
              len INTEGER NOT NULL, size INTEGER NOT NULL, data BLOB);
            CREATE TABLE dead_blobs(blob INTEGER PRIMARY KEY, vol INTEGER NOT NULL);
            CREATE VIRTUAL TABLE search USING fts5(t, content='', contentless_delete=1, detail=none, tokenize='trigram');
            PRAGMA user_version=1;
            """));
    }

    // ---------- запись ----------

    const int DraftBytes = 2_000_000; // от полумиллиона точек: мелкие картинки и так сжимаются мгновенно

    /// <summary>Тяжёлая часть без обращения к базе: сжатие картинки, проверка, миниатюра. Можно звать из любого потока.
    /// quick: большую картинку сохранить как черновик, чтобы она появилась в истории сразу.</summary>
    public static void Prepare(NewClip c, bool quick = false)
    {
        if (c.Prepared) return;
        if (c.Pixels is { } px)
        {
            c.Draft = quick && px.Bgra.Length >= DraftBytes;
            if (c.Draft && c.OriginalPng is { } o) { c.Parts.Add((Part.Png, o)); c.Draft = !Normalizer.PngNeedsOriginal(o); } // готовый PNG уже без потерь
            else c.Parts.Add(Compress(px, c.OriginalPng, c.Draft));
            c.Thumb = MakeThumb(px);
            c.Pixels = null; c.OriginalPng = null;
        }
        else if (c.Parts.Find(p => p.part == Part.Jpeg).data is { } j && Wic.Decode(j) is { } jp) c.Thumb = MakeThumb(jp);
        foreach (var (p, d) in c.Parts) c.Packed[d] = Pack(d, IsPicture(p));
        c.Prepared = true;
    }

    static (Part part, byte[] data) Compress(Pixels px, byte[]? png, bool fast)
    {
        byte[] fci = ImageCodec.Encode(px, fast);
        if (!ImageCodec.Decode(fci).Bgra.AsSpan().SequenceEqual(px.Bgra)) throw new InvalidOperationException("Кодек вернул другую картинку"); // без потерь — значит проверяем
        return png is not null && (png.Length <= fci.Length || Normalizer.PngNeedsOriginal(png)) ? (Part.Png, png) : (Part.Image, fci);
    }

    static bool IsPicture(Part p) => p is Part.Image or Part.Png or Part.Jpeg;

    /// <summary>Сохраняет запись. Уже известное содержание не дублируется, а поднимается наверх.</summary>
    public (long id, bool isNew, long old) Add(NewClip c, bool quick = false)
    {
        long old = Find(c.Hash);
        if (old == 0) old = FindOld(c);
        if (old == 0) Prepare(c, quick);
        byte[]? thumb = c.Thumb;
        long result = 0;
        Main.Tx(() =>
        {
            int app = AppFor(c.AppPath);
            if (old != 0) { result = Raise(old, c, app); return; }
            using (var s = Main.Prep("INSERT INTO clips(time,kind,flags,app,size,width,height,color,hash,preview,url,title) VALUES(?1,?2,?3,?4,?5,?6,?7,?8,?9,?10,?11,?12)"))
            {
                s.Bind(1, c.Time).Bind(2, (long)c.Kind).Bind(3, (long)c.Flags).Bind(4, app).Bind(5, c.Size).Bind(6, c.Width).Bind(7, c.Height).Bind(8, c.Color)
                 .Bind(9, c.Hash).Bind(10, c.Preview).Bind(11, c.Url).Bind(12, c.Title).Done();
            }
            result = Main.LastId;
            PutParts(result, c, thumb);
            Index(result, c.SearchText);
            Main.Run("UPDATE apps SET count=count+1 WHERE id=?1", app);
        });
        return (result, old == 0, old);
    }

    long Find(byte[] hash) { using var s = Main.Prep("SELECT id FROM clips WHERE hash=?1"); s.Bind(1, hash); return s.Step() ? s.Long(0) : 0; }

    /// <summary>Та же картинка от версии 1.0.0. Старый хэш считается долго, поэтому только если есть запись с таким же размером и средним цветом.</summary>
    long FindOld(NewClip c)
    {
        if (_oldHash == 0 || c.Kind != ClipKind.Image || c.Pixels is not { } px) return 0;
        const string same = "SELECT 1 FROM clips WHERE kind=3 AND id<=?1 AND width=?2 AND height=?3 AND color=?4 AND deleted";
        if (Main.Long($"SELECT EXISTS({same}=0) OR EXISTS({same}<>0)", _oldHash, c.Width, c.Height, c.Color) == 0) return 0;
        long id = Find(Normalizer.OldImageHash(px));
        if (id != 0) { using var s = Main.Prep("UPDATE clips SET hash=?2 WHERE id=?1"); s.Bind(1, id).Bind(2, c.Hash).Done(); }
        return id;
    }

    long Raise(long old, NewClip c, int app)
    {
        long id = Main.Long("SELECT seq FROM sqlite_sequence WHERE name='clips'") + 1;
        int was = (int)Main.Long("SELECT app FROM clips WHERE id=?1", old);
        bool rich = (c.Flags & (ClipFlags.Html | ClipFlags.Rtf)) != 0;
        using (var s = Main.Prep("UPDATE clips SET id=?2, time=?3, app=?4, copies=copies+1, deleted=0, title=?5, url=CASE WHEN ?6='' THEN url ELSE ?6 END, flags=(flags&?7)|?8 WHERE id=?1"))
            s.Bind(1, old).Bind(2, id).Bind(3, c.Time).Bind(4, app).Bind(5, c.Title).Bind(6, c.Url)
             .Bind(7, rich ? (long)~(ClipFlags.Html | ClipFlags.Rtf) : -1L).Bind(8, (long)c.Flags).Done();
        Main.Run("UPDATE sqlite_sequence SET seq=?1 WHERE name='clips'", id);
        Main.Run("UPDATE parts SET clip=?2 WHERE clip=?1", old, id);
        if (rich) // текст тот же, оформление берём свежее
        {
            foreach (var p in (ReadOnlySpan<Part>)[Part.Html, Part.Rtf]) DropPart(id, p);
            foreach (var (p, d) in c.Parts) if (p is Part.Html or Part.Rtf) PutPart(id, p, d, Pack(d, false));
        }
        Main.Run("DELETE FROM search WHERE rowid=?1", old);
        Index(id, c.SearchText);
        if (was != app) { Main.Run("UPDATE apps SET count=count-1 WHERE id=?1", was); Main.Run("UPDATE apps SET count=count+1 WHERE id=?1", app); }
        return id;
    }

    void Index(long id, string text)
    {
        using var s = Main.Prep("INSERT INTO search(rowid,t) VALUES(?1,?2)");
        s.Bind(1, id).Bind(2, text.Replace('\0', ' ')).Done();
    }

    void PutParts(long id, NewClip c, byte[]? thumb)
    {
        foreach (var (p, d) in c.Parts)
        {
            long blob = PutPart(id, p, d, c.Packed[d]);
            if (c.Draft && IsPicture(p)) Main.Run("INSERT OR IGNORE INTO drafts VALUES(?1)", blob);
            if (thumb is null || !IsPicture(p)) continue;
            using var s = _thumbs.Prep("INSERT OR REPLACE INTO thumbs VALUES(?1,?2)");
            s.Bind(1, blob).Bind(2, thumb).Done();
        }
    }

    long PutPart(long clip, Part p, byte[] d, (byte[] stored, int codec) packed)
    {
        long b = PutBlob(d.Length, packed.stored, packed.codec);
        Main.Run("INSERT OR REPLACE INTO parts VALUES(?1,?2,?3)", clip, (long)p, b);
        return b;
    }

    long PutBlob(int rawLen, byte[] stored, int codec)
    {
        byte[] hash = SHA256.HashData(stored)[..16];
        using (var f = Main.Prep("SELECT id FROM blobs WHERE hash=?1")) { f.Bind(1, hash); if (f.Step()) { long have = f.Long(0); return have; } }
        bool inline = stored.Length <= InlineMax;
        if (!inline && _curBytes > VolumeMax) { _curVol++; _curBytes = 0; }
        using (var s = Main.Prep("INSERT INTO blobs(hash,vol,codec,len,size,data) VALUES(?1,?2,?3,?4,?5,?6)"))
        {
            s.Bind(1, hash).Bind(2, inline ? 0 : _curVol).Bind(3, codec).Bind(4, rawLen).Bind(5, stored.Length);
            if (inline) s.Bind(6, stored); else s.BindNull(6);
            s.Done();
        }
        long id = Main.LastId;
        if (!inline)
        {
            // Том фиксируется раньше history.db. При сбое между ними номер выдастся снова и REPLACE затрёт сироту
            using var v = Vol(_curVol)!.Prep("INSERT OR REPLACE INTO blob VALUES(?1,?2)");
            v.Bind(1, id).Bind(2, stored).Done();
            _curBytes += stored.Length + 200;
        }
        return id;
    }

    static (byte[] stored, int codec) Pack(byte[] raw, bool compressed)
    {
        if (compressed || raw.Length < 48) return (raw, 0);
        byte[] t = System.Buffers.ArrayPool<byte>.Shared.Rent(BrotliEncoder.GetMaxCompressedLength(raw.Length));
        try
        {
            int q = raw.Length <= 32 << 10 ? 11 : raw.Length <= 4 << 20 ? 9 : 6;
            int window = Math.Clamp(System.Numerics.BitOperations.Log2((uint)raw.Length) + 1, 16, 24); // окно больше текста только тратит время
            return BrotliEncoder.TryCompress(raw, t, out int n, q, window) && n < raw.Length ? (t.AsSpan(0, n).ToArray(), 1) : (raw, 0);
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(t); }
    }

    static byte[] MakeThumb(Pixels p)
    {
        var t = ImageCodec.Downscale(p, 320, 180);
        return Wic.Encode(t, jpeg: !t.Alpha);
    }

    int AppFor(string path)
    {
        string exe = Path.GetFileName(path);
        using (var s = Main.Prep("SELECT id,path FROM apps WHERE exe=?1"))
        {
            s.Bind(1, exe);
            if (s.Step())
            {
                int id = s.Int(0);
                if (path.Length > exe.Length && s.Text(1) != path) SaveApp(path, exe, id);
                return id;
            }
        }
        SaveApp(path, exe, 0);
        return (int)Main.LastId;
    }

    void SaveApp(string path, string exe, int id)
    {
        string name = exe.Length == 0 ? "Неизвестно" : Path.GetFileNameWithoutExtension(exe);
        try { if (path.Length > exe.Length && System.Diagnostics.FileVersionInfo.GetVersionInfo(path).FileDescription is { Length: > 0 } d) name = d.Trim(); } catch (IOException) { }
        using var s = Main.Prep(id == 0 ? "INSERT INTO apps(exe,path,name) VALUES(?1,?2,?3)" : "UPDATE apps SET path=?2, name=?3 WHERE exe=?1");
        s.Bind(1, exe).Bind(2, path).Bind(3, name).Done();
    }

    // ---------- черновики картинок ----------

    public List<long> Drafts() { var l = new List<long>(); using var s = Main.Prep("SELECT blob FROM drafts ORDER BY blob"); while (s.Step()) l.Add(s.Long(0)); return l; }

    /// <summary>Плотно сжимает черновик. Только читает базу, поэтому работает в своём потоке со своим соединением. null: сжимать нечего.</summary>
    public (Part part, byte[] data)? Squeeze(long blob)
    {
        var (png, d) = Snapshot(() =>
        {
            var p = (Part)Main.Long("SELECT part FROM parts WHERE blob=?1 LIMIT 1", blob);
            return (p == Part.Png, p is Part.Image or Part.Png ? Read(Main.Long("SELECT clip FROM parts WHERE blob=?1 LIMIT 1", blob), p) : null);
        });
        return d is not null && (png ? Wic.Decode(d) : ImageCodec.Decode(d)) is { } px ? Compress(px, png ? d : null, fast: false) : null;
    }

    /// <summary>Ставит плотную картинку на место черновика. Старое тело и его миниатюру уберёт FinishDeletes: окно ещё может их показывать.</summary>
    public void FinishDraft(long blob, (Part part, byte[] data)? better) => Main.Tx(() =>
    {
        if (better is { } b && b.data.Length < Main.Long("SELECT size FROM blobs WHERE id=?1", blob))
        {
            long id = PutBlob(b.data.Length, b.data, 0);
            _thumbs.Run("INSERT OR REPLACE INTO thumbs SELECT ?2,data FROM thumbs WHERE blob=?1", blob, id);
            Main.Run("UPDATE parts SET blob=?2, part=?3 WHERE blob=?1", blob, id, (long)b.part);
            Main.Run("INSERT OR IGNORE INTO dead_blobs SELECT id,vol FROM blobs WHERE id=?1", blob);
            Main.Run("DELETE FROM blobs WHERE id=?1", blob);
        }
        Main.Run("DELETE FROM drafts WHERE blob=?1", blob);
    });

    public void SetPinned(long id, bool on) => Main.Run("UPDATE clips SET flags=(flags&~1)|?2 WHERE id=?1", id, on ? 1 : 0);

    /// <summary>Мягкое удаление: запись исчезает из списка, но её можно вернуть.</summary>
    public void SetDeleted(long id, bool on) => Main.Run("UPDATE clips SET deleted=?2 WHERE id=?1", id, on ? DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() : 0);

    /// <summary>Одно действие над пачкой записей одной транзакцией.</summary>
    public void Many(ReadOnlySpan<long> ids, uint action)
    {
        var all = ids.ToArray();
        Main.Tx(() =>
        {
            foreach (long id in all)
                switch (action) { case Ipc.Pin: SetPinned(id, true); break; case Ipc.Unpin: SetPinned(id, false); break; case Ipc.Delete: SetDeleted(id, true); break; case Ipc.Undelete: SetDeleted(id, false); break; }
        });
    }

    /// <summary>Самая свежая запись не позже указанного времени: её место в списке номеров. Номера растут вместе со временем.</summary>
    public int IndexAt(long[] ids, long time)
    {
        int a = 0, b = ids.Length;
        while (a < b) { int m = (a + b) / 2; if (Main.Long("SELECT time FROM clips WHERE id=?1", ids[m]) <= time) a = m + 1; else b = m; }
        return Math.Max(0, a - 1);
    }

    /// <summary>Сколько записей из этих номеров (по возрастанию) пришлось на каждый день по местному времени.</summary>
    public Dictionary<DateTime, int> Days(long[] ids)
    {
        var days = new Dictionary<DateTime, int>(); if (ids.Length == 0) return days;
        using var s = Main.Prep("SELECT id,time FROM clips WHERE id>=?1 AND id<=?2 ORDER BY id"); s.Bind(1, ids[0]).Bind(2, ids[^1]);
        long from = 0, to = 0; int n = 0, i = 0; DateTime day = default; // соседние записи обычно одного дня: часовой пояс считаем один раз на день
        while (i < ids.Length && s.Step())
        {
            long id = s.Long(0); while (i < ids.Length && ids[i] < id) i++;
            if (i == ids.Length || ids[i] != id) continue;
            long t = s.Long(1); i++;
            if (t < from || t >= to)
            {
                if (n > 0) days[day] = days.GetValueOrDefault(day) + n;
                n = 0; day = DateTimeOffset.FromUnixTimeMilliseconds(t).LocalDateTime.Date; from = new DateTimeOffset(day).ToUnixTimeMilliseconds(); to = new DateTimeOffset(day.AddDays(1)).ToUnixTimeMilliseconds();
            }
            n++;
        }
        if (n > 0) days[day] = days.GetValueOrDefault(day) + n;
        return days;
    }

    /// <summary>Окончательно убирает записи, удалённые раньше указанного времени.</summary>
    public int Purge(long before)
    {
        int n = 0;
        while (Main.Long("SELECT id FROM clips WHERE deleted<>0 AND deleted<?1 LIMIT 1", before) is var id and not 0)
        {
            Main.Tx(() =>
            {
                foreach (var p in Enum.GetValues<Part>()) DropPart(id, p);
                Main.Run("DELETE FROM search WHERE rowid=?1", id);
                Main.Run("UPDATE apps SET count=count-1 WHERE id=(SELECT app FROM clips WHERE id=?1)", id);
                Main.Run("DELETE FROM clips WHERE id=?1", id);
            });
            n++;
        }
        if (n > 0) FinishDeletes();
        return n;
    }

    void DropPart(long clip, Part p)
    {
        long blob = Main.Long("SELECT blob FROM parts WHERE clip=?1 AND part=?2", clip, (long)p);
        if (blob == 0) return;
        Main.Run("DELETE FROM parts WHERE clip=?1 AND part=?2", clip, (long)p);
        if (Main.Long("SELECT count(*) FROM parts WHERE blob=?1", blob) > 0) return;
        Main.Run("INSERT OR IGNORE INTO dead_blobs SELECT id,vol FROM blobs WHERE id=?1", blob);
        Main.Run("DELETE FROM blobs WHERE id=?1", blob);
    }

    /// <summary>Чистит тома после фиксации в history.db. Прерванная чистка продолжится при следующем запуске.</summary>
    public int FinishDeletes()
    {
        var dead = new List<(long blob, int vol)>();
        using (var s = Main.Prep("SELECT blob,vol FROM dead_blobs")) while (s.Step()) dead.Add((s.Long(0), s.Int(1)));
        foreach (var (blob, vol) in dead)
        {
            if (vol != 0 && Vol(vol) is { } v)
            {
                if (vol == _curVol) _curBytes = Math.Max(0, _curBytes - v.Long("SELECT length(data)+200 FROM blob WHERE id=?1", blob)); // место займут следующие
                v.Run("DELETE FROM blob WHERE id=?1", blob);
            }
            _thumbs.Run("DELETE FROM thumbs WHERE blob=?1", blob);
            Main.Run("DELETE FROM dead_blobs WHERE blob=?1", blob);
        }
        return dead.Count;
    }

    // ---------- чтение ----------

    string VolPath(int n) => Path.Combine(Dir, $"blobs-{n:0000}.db");

    Db? Vol(int n)
    {
        if (_vols.TryGetValue(n, out var d)) return d;
        string p = VolPath(n);
        if (_ro && !File.Exists(p)) return null;
        if (_vols.Count > 12) { foreach (var (k, v) in _vols.ToArray()) if (k != _curVol) { v.Dispose(); _vols.Remove(k); } }
        d = new Db(p, _ro);
        if (!_ro) d.Exec("PRAGMA page_size=8192; PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA cache_size=-2000; CREATE TABLE IF NOT EXISTS blob(id INTEGER PRIMARY KEY, data BLOB NOT NULL)");
        return _vols[n] = d;
    }

    /// <summary>Тело записи. null: такой части нет. InvalidDataException: данные повреждены.</summary>
    public byte[]? Read(long clip, Part part)
    {
        long blob; int vol, codec, len; byte[] stored, hash;
        using (var s = Main.Prep("SELECT b.id,b.vol,b.codec,b.len,b.hash,b.data FROM parts p JOIN blobs b ON b.id=p.blob WHERE p.clip=?1 AND p.part=?2"))
        {
            s.Bind(1, clip).Bind(2, (long)part);
            if (!s.Step()) return null;
            blob = s.Long(0); vol = s.Int(1); codec = s.Int(2); len = s.Int(3); hash = s.Span(4).ToArray(); stored = s.Span(5).ToArray();
        }
        if (vol != 0)
        {
            using var v = (Vol(vol) ?? throw new InvalidDataException($"Нет файла {VolPath(vol)}")).Prep("SELECT data FROM blob WHERE id=?1");
            v.Bind(1, blob);
            stored = v.Step() ? v.Span(0).ToArray() : throw new InvalidDataException($"В томе {vol} нет записи {blob}");
        }
        if (!SHA256.HashData(stored).AsSpan(0, 16).SequenceEqual(hash)) throw new InvalidDataException($"Запись {clip} повреждена");
        if (codec == 0) return stored;
        var raw = new byte[len];
        return BrotliDecoder.TryDecompress(stored, raw, out int n) && n == len ? raw : throw new InvalidDataException($"Запись {clip} повреждена");
    }

    public string ReadText(long clip)
    {
        if ((Read(clip, Part.Text) ?? Read(clip, Part.Files)) is { } t) return Encoding.UTF8.GetString(t);
        using var s = Main.Prep("SELECT preview FROM clips WHERE id=?1 AND (flags&32)<>0"); s.Bind(1, clip);
        return s.Step() ? s.Text(0) : "";
    }

    public Pixels? ReadImage(long clip)
    {
        var (f, o, r) = Snapshot(() => Read(clip, Part.Image) is { } i ? (i, null, null) : (Read(clip, Part.Png) ?? Read(clip, Part.Jpeg)) is { } p ? (null, p, null) : ((byte[]?)null, (byte[]?)null, Read(clip, Part.Raw)));
        return f is not null ? ImageCodec.Decode(f) : o is not null ? Wic.Decode(o) : r is not null ? Dib.Parse(r) : null;
    }

    /// <summary>Несколько запросов видят базу в одном и том же состоянии: иначе черновик могут заменить между ними.</summary>
    T Snapshot<T>(Func<T> read)
    {
        Main.Exec("BEGIN");
        try { return read(); } finally { Main.Exec("COMMIT"); }
    }

    public byte[]? Thumb(long blob) { using var s = _thumbs.Prep("SELECT data FROM thumbs WHERE blob=?1"); s.Bind(1, blob); return s.Step() ? s.Span(0).ToArray() : null; }

    /// <summary>Номера записей по возрастанию (новые в конце).</summary>
    public long[] Ids(Filter f)
    {
        string sql = f switch
        {
            { Deleted: true } => "SELECT id FROM clips WHERE deleted<>0 ORDER BY id",
            { Pinned: true } => "SELECT id FROM clips WHERE deleted=0 AND (flags&1)=1 ORDER BY id",
            { Kind: not null, App: not 0 } => "SELECT id FROM clips WHERE deleted=0 AND kind=?1 AND app=?2 ORDER BY id",
            { Kind: not null } => "SELECT id FROM clips WHERE deleted=0 AND kind=?1 ORDER BY id",
            { App: not 0 } => "SELECT id FROM clips WHERE deleted=0 AND app=?2 AND ?1=0 ORDER BY id",
            _ => "SELECT id FROM clips WHERE deleted=0 ORDER BY id"
        };
        var l = new List<long>();
        using var s = Main.Prep(sql);
        if (sql.Contains("?1")) s.Bind(1, (long)(f.Kind ?? 0));
        if (sql.Contains("?2")) s.Bind(2, f.App);
        while (s.Step()) l.Add(s.Long(0));
        return [.. l];
    }

    const string RowCols = "c.id,c.time,c.kind,c.flags,c.app,c.copies,c.size,c.width,c.height,c.color,c.preview,c.url,c.title,(SELECT blob FROM parts p WHERE p.clip=c.id AND p.part IN(4,6,7) LIMIT 1)";
    static ClipRow RowOf(Stmt s) => new(s.Long(0), s.Long(1), (ClipKind)s.Int(2), (ClipFlags)s.Int(3), s.Int(4), s.Int(5), s.Long(6), s.Int(7), s.Int(8), s.Int(9), s.Text(10), s.Text(11), s.Text(12), s.Long(13));

    public ClipRow? Row(long id) { using var s = Main.Prep($"SELECT {RowCols} FROM clips c WHERE c.id=?1"); s.Bind(1, id); return s.Step() ? RowOf(s) : null; }

    public List<AppInfo> Apps()
    {
        var l = new List<AppInfo>();
        using var s = Main.Prep("SELECT id,path,name,count FROM apps WHERE count>0 ORDER BY count DESC");
        while (s.Step()) l.Add(new(s.Int(0), s.Text(1), s.Text(2), s.Long(3)));
        return l;
    }

    // ---------- поиск ----------

    /// <summary>
    /// Все слова запроса, где угодно в тексте, без учёта регистра. Новые записи первыми, порциями: первая сразу.
    /// <paramref name="scope"/> — номера текущего фильтра по возрастанию (null = вся живая история).
    /// </summary>
    public void Search(string query, long[]? scope, Action<List<long>> batch, CancellationToken stop)
    {
        var words = query.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return;
        var grams = new List<string>();
        bool exact = true;
        foreach (var w in words)
        {
            var r = w.EnumerateRunes().ToArray();
            if (r.Length != 3) exact = false;
            for (int i = 0; i + 3 <= r.Length; i++) grams.Add($"{r[i]}{r[i + 1]}{r[i + 2]}");
        }
        scope ??= Ids(default);
        var found = new List<long>(); int size = 40;
        void Push(long id) { found.Add(id); if (found.Count < size) return; batch(found); found = []; size = 1000; }

        if (grams.Count > 0)
        {
            string match = string.Join(" AND ", grams.Select(g => g.ToLowerInvariant()).Distinct().Take(24).Select(g => $"\"{g.Replace("\"", "\"\"")}\""));
            using var s = Main.Prep("SELECT rowid FROM search WHERE search MATCH ?1 ORDER BY rowid DESC");
            s.Bind(1, match);
            while (!stop.IsCancellationRequested && s.Step())
            {
                long id = s.Long(0);
                if (Array.BinarySearch(scope, id) >= 0 && (exact || Contains(id, words))) Push(id);
            }
        }
        else // одна-две буквы: индекс не помогает, смотрим начало записей
            for (int i = scope.Length - 1; i >= 0 && !stop.IsCancellationRequested; i--)
                if (Contains(scope[i], words, previewOnly: true)) Push(scope[i]);
        if (found.Count > 0 && !stop.IsCancellationRequested) batch(found);
    }

    bool Contains(long id, string[] words, bool previewOnly = false)
    {
        string head; bool image;
        using (var s = Main.Prep("SELECT preview,url,title,kind FROM clips WHERE id=?1"))
        {
            s.Bind(1, id);
            if (!s.Step()) return false;
            image = s.Int(3) == (int)ClipKind.Image;
            head = (image ? s.Text(2) : s.Text(0)) + "\n" + s.Text(1);
        }
        static bool All(string t, string[] w) { foreach (var x in w) if (!t.Contains(x, StringComparison.OrdinalIgnoreCase)) return false; return true; }
        if (All(head, words)) return true;
        if (image || previewOnly) return false;
        try { return All(ReadText(id) + "\n" + head, words); }
        catch (InvalidDataException) { return false; }
    }

    // ---------- настройки и обслуживание ----------

    public string Get(string key, string def = "") { using var s = Main.Prep("SELECT value FROM settings WHERE key=?1"); s.Bind(1, key); return s.Step() ? s.Text(0) : def; }
    public void Set(string key, string value) { using var s = Main.Prep("INSERT OR REPLACE INTO settings VALUES(?1,?2)"); s.Bind(1, key).Bind(2, value).Done(); }

    /// <summary>Копия history.db раз в неделю, хранятся две. Тома в ней не дублируются.</summary>
    public void BackupIfDue()
    {
        string b = Path.Combine(Dir, "backup"), last = Path.Combine(b, "history-1.db"), prev = Path.Combine(b, "history-2.db"), tmp = Path.Combine(b, "history.tmp");
        if (File.Exists(last) && DateTime.UtcNow - File.GetLastWriteTimeUtc(last) < TimeSpan.FromDays(7)) return;
        Directory.CreateDirectory(b);
        File.Delete(tmp);
        using (var db = new Db(Path.Combine(Dir, "history.db")))
        {
            using (var q = db.Prep("PRAGMA quick_check(1)")) if (!q.Step() || q.Text(0) != "ok") throw new InvalidDataException("history.db не прошла проверку, копия не обновлена: " + q.Text(0));
            using var s = db.Prep("VACUUM INTO ?1");
            s.Bind(1, tmp).Done();
        }
        if (File.Exists(last)) File.Move(last, prev, true);
        File.Move(tmp, last);
    }

    /// <summary>Передаёт все соединения потоку, который обратится к ним следующим.</summary>
    public void HandOff() { Main.HandOff(); _thumbs.HandOff(); foreach (var v in _vols.Values) v.HandOff(); }

    public void Dispose()
    {
        foreach (var v in _vols.Values) v.Dispose();
        _thumbs.Dispose(); Main.Dispose();
    }
}
