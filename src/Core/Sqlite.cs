using System.Runtime.InteropServices;
using System.Text;

namespace FastClip;

/// <summary>Тонкая обёртка над C API SQLite. Одно соединение = один поток.</summary>
public sealed unsafe partial class Db : IDisposable
{
    const string L = "e_sqlite3";
    [LibraryImport(L)] private static partial int sqlite3_open_v2(byte* file, out nint db, int flags, nint vfs);
    [LibraryImport(L)] private static partial int sqlite3_close_v2(nint db);
    [LibraryImport(L)] private static partial int sqlite3_prepare_v3(nint db, byte* sql, int n, uint flags, out nint st, out byte* tail);
    [LibraryImport(L)] private static partial byte* sqlite3_errmsg(nint db);
    [LibraryImport(L)] private static partial int sqlite3_extended_errcode(nint db);
    [LibraryImport(L)] private static partial int sqlite3_busy_timeout(nint db, int ms);
    [LibraryImport(L)] private static partial long sqlite3_last_insert_rowid(nint db);

    readonly nint _h;
    readonly Dictionary<string, Stmt> _cache = [];
    public string Path { get; }

    public Db(string path, bool readOnly = false)
    {
        Path = path;
        // UI открывает базу READWRITE + query_only: так он может читать WAL, но не может писать
        int flags = readOnly ? 0x2 | 0x8000 : 0x2 | 0x4 | 0x8000; // READWRITE [| CREATE] | NOMUTEX
        fixed (byte* p = Encoding.UTF8.GetBytes(path + '\0'))
        {
            int r = sqlite3_open_v2(p, out _h, flags, 0);
            if (r != 0) { var m = Error(); sqlite3_close_v2(_h); throw new DbException(r, $"{m}: {path}"); }
        }
        sqlite3_busy_timeout(_h, 5000);
        if (readOnly) Exec("PRAGMA query_only=1");
    }

    string Error() => _h == 0 ? "нет соединения" : Marshal.PtrToStringUTF8((nint)sqlite3_errmsg(_h)) ?? "";
    internal DbException Fail(string sql) => new(sqlite3_extended_errcode(_h), $"{Error()} [{sql}]");
    public long LastId => sqlite3_last_insert_rowid(_h);

    int _thread;
    /// <summary>Соединение переходит к другому потоку. Без этого обращение из чужого потока — ошибка, а не порча данных.</summary>
    public void HandOff() => _thread = 0;

    /// <summary>Готовый запрос из кэша. Dispose возвращает его обратно.</summary>
    public Stmt Prep(string sql)
    {
        int me = Environment.CurrentManagedThreadId;
        if (_thread == 0) _thread = me; else if (_thread != me) throw new InvalidOperationException("Соединение с базой использует другой поток");
        if (_cache.TryGetValue(sql, out var s) && !s.Busy) { s.Busy = true; return s; }
        nint st; byte* tail;
        fixed (byte* p = Encoding.UTF8.GetBytes(sql + '\0'))
            if (sqlite3_prepare_v3(_h, p, -1, 1, out st, out tail) != 0) throw Fail(sql);
        var n = new Stmt(this, st, sql) { Busy = true };
        if (s is null) { _cache[sql] = n; n.Cached = true; }
        return n;
    }

    /// <summary>Несколько команд без параметров.</summary>
    public void Exec(string sql)
    {
        var bytes = Encoding.UTF8.GetBytes(sql + '\0');
        fixed (byte* start = bytes)
        {
            byte* p = start;
            while (*p != 0)
            {
                if (sqlite3_prepare_v3(_h, p, -1, 0, out nint st, out byte* tail) != 0) throw Fail(sql);
                p = tail;
                if (st == 0) continue;
                using var s = new Stmt(this, st, sql);
                while (s.Step()) { }
            }
        }
    }

    public long Long(string sql, params ReadOnlySpan<long> args)
    {
        using var s = Prep(sql);
        for (int i = 0; i < args.Length; i++) s.Bind(i + 1, args[i]);
        return s.Step() ? s.Long(0) : 0;
    }

    public void Run(string sql, params ReadOnlySpan<long> args) => Long(sql, args);

    public void Tx(Action body)
    {
        Exec("BEGIN IMMEDIATE");
        try { body(); Exec("COMMIT"); }
        catch { try { Exec("ROLLBACK"); } catch (DbException) { } throw; }
    }

    public void Dispose()
    {
        foreach (var s in _cache.Values) s.Free();
        _cache.Clear();
        sqlite3_close_v2(_h);
    }
}

public sealed class DbException(int code, string message) : Exception(message) { public int Code => code; }

public sealed unsafe partial class Stmt : IDisposable
{
    const string L = "e_sqlite3";
    [LibraryImport(L)] private static partial int sqlite3_step(nint st);
    [LibraryImport(L)] private static partial int sqlite3_reset(nint st);
    [LibraryImport(L)] private static partial int sqlite3_clear_bindings(nint st);
    [LibraryImport(L)] private static partial int sqlite3_finalize(nint st);
    [LibraryImport(L)] private static partial int sqlite3_bind_int64(nint st, int i, long v);
    [LibraryImport(L)] private static partial int sqlite3_bind_null(nint st, int i);
    [LibraryImport(L)] private static partial int sqlite3_bind_text(nint st, int i, byte* p, int n, nint free);
    [LibraryImport(L)] private static partial int sqlite3_bind_blob(nint st, int i, byte* p, int n, nint free);
    [LibraryImport(L)] private static partial long sqlite3_column_int64(nint st, int i);
    [LibraryImport(L)] private static partial byte* sqlite3_column_text(nint st, int i);
    [LibraryImport(L)] private static partial byte* sqlite3_column_blob(nint st, int i);
    [LibraryImport(L)] private static partial int sqlite3_column_bytes(nint st, int i);

    readonly Db _db; nint _st; readonly string _sql;
    internal bool Busy, Cached;
    internal Stmt(Db db, nint st, string sql) { _db = db; _st = st; _sql = sql; }

    const nint Transient = -1; // SQLite делает свою копию
    void Check(int r) { if (r != 0) throw _db.Fail(_sql); }
    public Stmt Bind(int i, long v) { Check(sqlite3_bind_int64(_st, i, v)); return this; }
    public Stmt Bind(int i, string? v)
    {
        if (v is null) { Check(sqlite3_bind_null(_st, i)); return this; }
        var b = Encoding.UTF8.GetBytes(v);
        fixed (byte* p = b) { byte z = 0; Check(sqlite3_bind_text(_st, i, b.Length == 0 ? &z : p, b.Length, Transient)); }
        return this;
    }
    public Stmt Bind(int i, ReadOnlySpan<byte> v)
    {
        fixed (byte* p = v) { byte z = 0; Check(sqlite3_bind_blob(_st, i, v.Length == 0 ? &z : p, v.Length, Transient)); }
        return this;
    }
    public Stmt BindNull(int i) { Check(sqlite3_bind_null(_st, i)); return this; }

    public bool Step() => sqlite3_step(_st) switch { 100 => true, 101 => false, _ => throw _db.Fail(_sql) };
    public void Done() { while (Step()) { } }

    public long Long(int i) => sqlite3_column_int64(_st, i);
    public int Int(int i) => (int)sqlite3_column_int64(_st, i);
    public string Text(int i) { var p = sqlite3_column_text(_st, i); return p == null ? "" : Encoding.UTF8.GetString(p, sqlite3_column_bytes(_st, i)); }
    /// <summary>Память живёт до следующего Step.</summary>
    public ReadOnlySpan<byte> Span(int i) { var p = sqlite3_column_blob(_st, i); return p == null ? default : new(p, sqlite3_column_bytes(_st, i)); }

    public void Dispose()
    {
        if (_st == 0) return;
        if (!Cached) { Free(); return; }
        sqlite3_reset(_st); sqlite3_clear_bindings(_st); Busy = false;
    }
    internal void Free() { if (_st != 0) sqlite3_finalize(_st); _st = 0; }
}
