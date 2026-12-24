using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using static FastClip.Win32;

namespace FastClip;

/// <summary>
/// Фоновая программа: слушает буфер, владеет базой, держит значок и горячую клавишу, следит за окном.
/// Потоки: главный (значок, клавиша, команды) · слушатель (только уведомления) · читатель (буфер) · писатель (разбор и база) · сжатие (черновики картинок).
/// </summary>
static unsafe class Program
{
    static string _dir = "";
    static string[] _args = [];
    static nint _shell, _listener, _icon;
    static uint _taskbarCreated;
    static volatile bool _paused, _exiting;
    static int _failed;
    static Store _store = null!;

    static readonly BlockingCollection<Action> Work = []; // работа для потока, который владеет базой
    static readonly AutoResetEvent ReadNow = new(false), SqueezeNow = new(false);
    static readonly CancellationTokenSource Stop = new();
    static long _queued; // байт в очереди писателя
    static volatile bool _writerDone; static Thread _writer = null!;

    const uint WM_ENDSESSION = 0x16, WM_QUERYENDSESSION = 0x11, WM_COPYDATA = 0x4A, WM_TIMER = 0x113, WM_HOTKEY = 0x312, WM_CLIPBOARDUPDATE = 0x31D, WM_TRAY = 0x8000 + 100;

    [STAThread]
    static int Main(string[] args)
    {
        _args = args; _dir = Paths.Data(args);
        if (args.Contains("--quit")) // закрыть работающую копию и дождаться, пока она всё допишет
        {
            nint old = Ipc.Agent(_dir);
            if (old == 0) return 0;
            GetWindowThreadProcessId(old, out uint pid);
            if (!ProcessPath(pid).Equals(Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) return 0; // работает другая копия, её не трогаем
            PostMessageW(old, Ipc.Quit, 0, 0);
            for (int i = 0; i < 200 && IsWindow(old); i++) Thread.Sleep(100);
            return IsWindow(old) ? 1 : 0;
        }
        if (args.Contains("--long-shot")) return LongShot.Run(args); // отдельный короткий процесс
        Directory.CreateDirectory(_dir);
        Log.File = Path.Combine(_dir, "fastclip.log");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("СБОЙ " + e.ExceptionObject);

        FileStream gate;
        try { gate = new(Path.Combine(_dir, "instance.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException)
        {
            nint h = Ipc.Agent(_dir);
            if (h != 0) { GetWindowThreadProcessId(h, out uint pid); AllowSetForegroundWindow(pid); PostMessageW(h, Ipc.ShowUi, 0, 0); }
            return 0;
        }
        using (gate)
        {
            try { _store = new Store(_dir); }
            catch (Exception e) { Log.Write("база не открылась: " + e); MessageBoxW(0, $"Не удалось открыть историю в папке\n{_dir}\n\n{e.Message}", "FastClip", 0x10); return 1; }

            // Всё нужное читаем до запуска потоков: дальше базой владеет только писатель
            long count = _store.Main.Long("SELECT count(*) FROM clips");
            string key = _store.Get("hotkey"); bool first = key.Length == 0; if (!first) _hotkey = key; _shotKey = _store.Get("hotkey.shot"); _paused = _store.Get("paused") == "1"; _muted = _store.Get("muted");
            _store.HandOff();
            _shell = MakeWindow(Ipc.AgentClass(_dir), &ShellProc, 0);
            _taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            _icon = LoadIconW(System.Diagnostics.Process.GetCurrentProcess().MainModule!.BaseAddress, 32512);
            var writer = _writer = new Thread(Writer) { Name = "writer", IsBackground = true }; writer.Start();
            new Thread(Reader) { Name = "reader", IsBackground = true, Priority = ThreadPriority.Highest }.Start();
            new Thread(Listener) { Name = "listener", IsBackground = true, Priority = ThreadPriority.Highest }.Start();
            new Thread(Squeezer) { Name = "squeezer", IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start(); SqueezeNow.Set(); // черновики прошлого запуска
            Tray(0); if (first) PickKey(); else RegisterKey(); RegisterShotKey();
            if (!args.Contains("--no-ui")) StartUi();
            SetTimer(_shell, 1, 3_600_000, 0); // раз в час: резервная копия и очистка корзины
            Work.Add(Maintain);
            Log.Write($"запуск, записей {count}");

            while (GetMessageW(out var m, 0, 0, 0) > 0) { TranslateMessage(m); DispatchMessageW(m); }
            _exiting = true;
            Tray(2);
            Stop.Cancel(); Work.Add(() => _writerDone = true); // всё, что уже скопировано, будет записано до этой отметки
            if (writer.Join(15_000)) { _store.HandOff(); _store.Dispose(); } else Log.Write("писатель не успел закончить");
            try { if (_ui is { HasExited: false }) _ui.Kill(); } catch (InvalidOperationException) { }
            Log.Write("выход");
        }
        return 0;
    }

    static nint MakeWindow(string cls, delegate* unmanaged<nint, uint, nuint, nint, nint> proc, nint parent)
    {
        fixed (char* n = cls) { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = proc, Name = n }; RegisterClassExW(c); }
        return CreateWindowExW(0x80 /* TOOLWINDOW */, cls, "FastClip", 0x80000000 /* POPUP */, 0, 0, 0, 0, parent, 0, 0, 0);
    }

    // ---------- слушатель буфера ----------

    static uint _seen; static long _burst; static nint _foreground;

    static void Listener()
    {
        _listener = MakeWindow("FastClip.Listener", &ListenProc, -3 /* HWND_MESSAGE */);
        if (!AddClipboardFormatListener(_listener)) Log.Write("AddClipboardFormatListener: " + Marshal.GetLastPInvokeError());
        ReadNow.Set(); // то, что скопировали до запуска
        while (GetMessageW(out var m, 0, 0, 0) > 0) DispatchMessageW(m);
    }

    [UnmanagedCallersOnly]
    static nint ListenProc(nint h, uint msg, nuint w, nint l)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            long now = Environment.TickCount64;
            if (_burst == 0) { _burst = now; _foreground = GetForegroundWindow(); }
            // Некоторые программы пишут буфер в несколько приёмов: короткая пауза, но не дольше 60 мс с первого уведомления.
            // Пустой буфер (Excel сначала очищает его) читатель не открывает, поэтому долго ждать незачем
            if (now - _burst >= 45) { KillTimer(h, 1); _burst = 0; ReadNow.Set(); } else SetTimer(h, 1, 15, 0);
            return 0;
        }
        if (msg == WM_TIMER) { KillTimer(h, 1); _burst = 0; ReadNow.Set(); return 0; }
        return DefWindowProcW(h, msg, w, l);
    }

    static void Reader()
    {
        while (!_exiting)
        {
            ReadNow.WaitOne();
            if (_paused || GetClipboardSequenceNumber() == _seen) continue;
            try
            {
                var r = new RawClip();
                (r.AppPath, r.Title) = Clipboard.Source(_foreground);
                long now = Environment.TickCount64;
                var res = Clipboard.Read(r, out uint seq, force: _waitFrom != 0 && now - _waitFrom > 300);
                if (res == Clipboard.Result.Later) { if (_waitFrom == 0) _waitFrom = now; Thread.Sleep(15); ReadNow.Set(); continue; }
                if (res == Clipboard.Result.Busy)
                {
                    if (GetClipboardSequenceNumber() == seq) { Thread.Sleep(500); if (++_busy < 20) { ReadNow.Set(); continue; } Lost("буфер занят другой программой"); }
                    else { ReadNow.Set(); continue; }
                }
                _busy = 0; _waitFrom = 0; _seen = seq;
                if (res != Clipboard.Result.Saved || IsMuted(r.AppPath)) continue;
                if (r.Title.Length == 0) r.Title = Clipboard.ShotTitle(r, _foreground);
                long size = r.Formats.Values.Sum(d => (long)d.Length);
                while (Interlocked.Read(ref _queued) > 512L << 20) Thread.Sleep(20); // ждём, но не теряем
                Interlocked.Add(ref _queued, size);
                Work.Add(() => { try { Save(r); } finally { Interlocked.Add(ref _queued, -size); } });
            }
            catch (InvalidOperationException) when (_exiting) { return; }
            catch (Exception e) { Log.Write("чтение буфера: " + e); Lost(e.Message); }
        }
    }
    static int _busy; static long _waitFrom;

    static volatile string _muted = "";
    static bool IsMuted(string app) => _muted.Length > 0 && _muted.Split('|').Contains(Path.GetFileName(app), StringComparer.OrdinalIgnoreCase);

    static void Lost(string why) { _failed++; Log.Write("копия не сохранена: " + why); Tray(1); }

    // ---------- писатель ----------

    static void Writer()
    {
        while (!_writerDone)
        {
            var a = Work.Take();
            try { a(); } catch (Exception e) { Log.Write("писатель: " + e); Tray(1); }
        }
    }

    static void Save(RawClip r)
    {
        var c = Normalizer.Make(r);
        if (c is null) return;
        for (int i = 0; ; i++)
            try
            {
                var (id, _, old) = _store.Add(c, quick: true); PostMessageW(_uiWnd, Ipc.NewClip, (nuint)old, (nint)id);
                if (c.Draft) SqueezeNow.Set();
                long ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() - r.Time; if (ms > 1000) Log.Write($"медленно: {c.Kind} {c.Width}×{c.Height}, до записи {ms} мс");
                return;
            }
            catch (DbException e) when (i < 30 && !_exiting) { Log.Write($"запись не удалась, повтор {i + 1}: {e.Message}"); Thread.Sleep(Math.Min(10_000, 200 << i)); } // диск полон или занят
            catch (DbException e) { Lost(e.Message); return; }
    }

    /// <summary>Черновики картинок сжимает плотно, когда копирование затихло. Базу меняет по-прежнему только писатель.</summary>
    static void Squeezer()
    {
        Store? s = null;
        while (!_exiting)
        {
            SqueezeNow.WaitOne();
            while (SqueezeNow.WaitOne(2000)) { }
            try
            {
                s ??= new Store(_dir, readOnly: true);
                foreach (long blob in s.Drafts())
                {
                    if (_exiting) return;
                    (Part, byte[])? better = null;
                    try { better = s.Squeeze(blob); } catch (InvalidDataException e) { Log.Write("черновик картинки: " + e.Message); }
                    var done = new ManualResetEventSlim();
                    Work.Add(() => { try { _store.FinishDraft(blob, better); } finally { done.Set(); } });
                    done.Wait();
                }
            }
            catch (Exception e) { Log.Write("сжатие картинок: " + e); } // черновик цел, попробуем в следующий раз
        }
    }

    static void Maintain()
    {
        try
        {
            bool stale = _store.Main.Long("SELECT count(*) FROM dead_blobs") > 0;
            _store.Purge(DateTimeOffset.UtcNow.AddDays(-30).ToUnixTimeMilliseconds()); _store.FinishDeletes();
            if (stale) PostMessageW(_uiWnd, Ipc.Changed, 0, 0); // в окне могли остаться номера прежних тел
            _store.BackupIfDue();
        }
        catch (Exception e) { Log.Write("обслуживание: " + e); }
    }

    // ---------- окно ----------

    static Process? _ui; static nint _uiWnd; static readonly List<long> Crashes = []; static bool _showWhenReady;

    static void StartUi()
    {
        string exe = Path.Combine(AppContext.BaseDirectory, "FastClip.UI.exe");
        if (_exiting || !File.Exists(exe)) return;
        var p = _ui = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--data", _dir }, UseShellExecute = false });
        if (p is null) return;
        p.EnableRaisingEvents = true;
        p.Exited += (_, _) =>
        {
            _uiWnd = 0;
            if (_exiting) return;
            long now = Environment.TickCount64; Crashes.RemoveAll(t => now - t > 300_000); Crashes.Add(now);
            Log.Write($"окно закрылось, код 0x{p.ExitCode:X8}");
            if (Crashes.Count <= 3) StartUi();
        };
    }

    static void Show()
    {
        nint prev = GetForegroundWindow();
        if (_uiWnd == 0 || !IsWindow(_uiWnd)) { _showWhenReady = true; if (_ui is null || _ui.HasExited) { Crashes.Clear(); StartUi(); } return; }
        GetWindowThreadProcessId(_uiWnd, out uint pid);
        AllowSetForegroundWindow(pid);
        PostMessageW(_uiWnd, Ipc.Show, 0, prev);
    }

    // ---------- значок, клавиша, команды ----------

    static bool _keyOk; static string _hotkey = "6,68"; // Ctrl+Shift+D
    static readonly (string keys, string name)[] FirstChoice = [("6,68", "Ctrl+Shift+D"), ("12,86", "Win+Shift+V"), ("9,86", "Win+Alt+V"), ("2,192", "Ctrl+Ё")];

    /// <summary>Первый запуск: берём первое сочетание, не занятое другой программой, запоминаем и показываем его.</summary>
    static void PickKey()
    {
        string name = "";
        foreach (var (keys, n) in FirstChoice) { _hotkey = keys; RegisterKey(); if (_keyOk) { name = n; break; } }
        if (_keyOk) { string k = _hotkey; Work.Add(() => _store.Set("hotkey", k)); } else { _hotkey = FirstChoice[0].keys; RegisterKey(); }
        Tray(1, _keyOk ? $"История буфера открывается по {name}. Сочетание можно сменить в настройках" : "Привычные сочетания клавиш заняты. Откройте историю щелчком по значку и выберите своё в настройках");
    }

    static void RegisterKey()
    {
        UnregisterHotKey(_shell, 1);
        string k = _hotkey;
        var p = k.Split(',');
        _keyOk = p.Length == 2 && uint.TryParse(p[0], out uint mod) && uint.TryParse(p[1], out uint vk) && (vk == 0 || RegisterHotKey(_shell, 1, mod | 0x4000 /* NOREPEAT */, vk));
        Work.Add(() => { _store.Set("hotkey.ok", _keyOk ? "1" : "0"); PostMessageW(_uiWnd, Ipc.Status, 0, 0); });
        if (!_keyOk) Log.Write("горячая клавиша занята: " + k);
        Tray(1);
    }

    static string _shotKey = "";
    static readonly string[] ShotChoice = ["3,44", "12,44", "3,83"]; // Ctrl+Alt+PrtSc, Win+Shift+PrtSc, Ctrl+Alt+S
    static void RegisterShotKey()
    {
        if (_shotKey.Length == 0) // первый запуск: берём первое свободное и запоминаем
        {
            _shotKey = Array.Find(ShotChoice, TryShotKey) ?? ShotChoice[0];
            string k = _shotKey; Work.Add(() => _store.Set("hotkey.shot", k));
        }
        bool ok = TryShotKey(_shotKey);
        Work.Add(() => { _store.Set("hotkey.shot.ok", ok ? "1" : "0"); PostMessageW(_uiWnd, Ipc.Status, 0, 0); });
        if (!ok) Log.Write("клавиша длинного снимка занята: " + _shotKey);
    }

    static bool TryShotKey(string key)
    {
        UnregisterHotKey(_shell, 2);
        return key.Split(',') is [var m, var k] && uint.TryParse(m, out uint mod) && uint.TryParse(k, out uint vk) && (vk == 0 || RegisterHotKey(_shell, 2, mod | 0x4000, vk));
    }

    static void StartLongShot()
    {
        using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { ArgumentList = { "--long-shot", "--data", _dir }, UseShellExecute = false });
        if (p is not null) AllowSetForegroundWindow((uint)p.Id);
    }

    static void Tray(uint msg, string info = "")
    {
        var d = new NOTIFYICONDATAW { Size = (uint)sizeof(NOTIFYICONDATAW), Hwnd = _shell, Id = 1, Flags = 1 | 2 | 4 | 0x80, Callback = WM_TRAY, Icon = _icon };
        string tip = _paused ? "FastClip: запись приостановлена" : _failed > 0 ? $"FastClip: не сохранено копий: {_failed}" : _keyOk ? "FastClip" : "FastClip: горячая клавиша занята другой программой";
        tip.AsSpan().CopyTo(new Span<char>(d.Tip, 127));
        if (info.Length > 0) { d.Flags |= 0x10; info.AsSpan(0, Math.Min(255, info.Length)).CopyTo(new Span<char>(d.Info, 255)); "FastClip запущен".AsSpan().CopyTo(new Span<char>(d.InfoTitle, 63)); }
        if (!Shell_NotifyIconW(msg, ref d) && msg == 0) SetTimer(_shell, 2, 2000, 0); // проводник ещё не запустился
        if (msg == 0) { d.Version = 4; Shell_NotifyIconW(4, ref d); }
    }

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static bool Autostart
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("FastClip") is not null; }
        set { using var k = Registry.CurrentUser.CreateSubKey(RunKey); if (value) k.SetValue("FastClip", $"\"{Environment.ProcessPath}\""); else k.DeleteValue("FastClip", false); }
    }

    static void Menu(int x, int y)
    {
        nint m = CreatePopupMenu();
        AppendMenuW(m, 0, 1, "Открыть историю");
        AppendMenuW(m, 0, 4, "Длинный снимок с прокруткой");
        AppendMenuW(m, 0x800, 0, null);
        AppendMenuW(m, _paused ? 8u : 0u, 2, "Приостановить запись");
        AppendMenuW(m, Autostart ? 8u : 0u, 3, "Запускать вместе с Windows");
        AppendMenuW(m, 0, 5, "Открыть папку истории");
        AppendMenuW(m, 0x800, 0, null);
        AppendMenuW(m, 0, 9, "Выход");
        SetForegroundWindow(_shell);
        int cmd = TrackPopupMenuEx(m, 0x100 | 2, x, y, _shell, 0);
        DestroyMenu(m);
        switch (cmd)
        {
            case 1: Show(); break;
            case 2: _paused = !_paused; bool on = _paused; Work.Add(() => { _store.Set("paused", on ? "1" : "0"); PostMessageW(_uiWnd, Ipc.Status, 0, 0); }); Tray(1); break;
            case 3: Autostart = !Autostart; break;
            case 4: StartLongShot(); break;
            case 5: Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_dir}\"") { UseShellExecute = false }); break;
            case 9: PostQuitMessage(0); break;
        }
    }

    static void Setting(string key, string value)
    {
        Work.Add(() => { _store.Set(key, value); PostMessageW(_uiWnd, Ipc.Status, 0, 0); });
        switch (key)
        {
            case "hotkey": _hotkey = value; RegisterKey(); break; // этот код уже идёт в потоке окна
            case "hotkey.shot": _shotKey = value; RegisterShotKey(); break;
            case "muted": _muted = value; break;
            case "paused": _paused = value == "1"; Tray(1); break;
            case "autostart": Autostart = value == "1"; break;
        }
    }

    [UnmanagedCallersOnly]
    static nint ShellProc(nint h, uint msg, nuint w, nint l)
    {
        try
        {
            switch (msg)
            {
                case WM_HOTKEY: if (w == 2) StartLongShot(); else Show(); return 0;
                case WM_TRAY:
                    uint ev = (uint)l & 0xFFFF;
                    if (ev is 0x400 or 0x401) Show(); // щелчок или клавиатура
                    else if (ev == 0x7B) Menu((short)(w & 0xFFFF), (short)(w >> 16 & 0xFFFF));
                    return 0;
                case WM_TIMER:
                    if (w == 1) Work.Add(Maintain); else if (w == 2) { KillTimer(h, 2); Tray(0); }
                    return 0;
                case WM_COPYDATA:
                    var d = (COPYDATASTRUCT*)l;
                    if (d->Id == Ipc.ManyId && d->Size >= 16) { var many = new ReadOnlySpan<long>(d->Data, (int)(d->Size / 8)).ToArray(); Command(() => _store.Many(many.AsSpan(1), (uint)many[0])); return 1; }
                    if (d->Id != Ipc.SettingId || d->Size > 65536) return 0;
                    var kv = new string((char*)d->Data, 0, (int)d->Size / 2).Split('\0', 2);
                    if (kv.Length == 2) Setting(kv[0], kv[1]);
                    return 1;
                case Ipc.UiReady: _uiWnd = l; if (_showWhenReady) { _showWhenReady = false; Show(); } return 0;
                case Ipc.ShowUi: Show(); return 0;
                case Ipc.Quit: PostQuitMessage(0); return 0;
                case WM_QUERYENDSESSION: return 1;
                case WM_ENDSESSION: if (w != 0) { _exiting = true; Work.Add(() => _writerDone = true); _writer.Join(4500); } return 0;
            }
            if (msg == _taskbarCreated && msg != 0) { Tray(0); return 0; }
        }
        catch (Exception e) { Log.Write("команда: " + e); return 0; }
        return DefWindowProcW(h, msg, w, l);
    }

    static void Command(Action a) => Work.Add(() => { a(); PostMessageW(_uiWnd, Ipc.Changed, 0, 0); });

}
