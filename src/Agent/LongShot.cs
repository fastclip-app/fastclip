using System.Runtime.InteropServices;
using static FastClip.Win32;

namespace FastClip;

/// <summary>
/// Длинный снимок: выбрать окно или область, прокрутить в любую сторону, получить одну картинку в буфере обмена.
/// Живёт в своём процессе (FastClip.exe --long-shot): большие картинки и сбои не касаются записи истории, а в историю снимок попадает обычным путём.
/// Прокручивает человек как угодно (колесо, полоса, перетаскивание) или сама программа по стрелке на панели.
/// </summary>
static unsafe partial class LongShot
{
    const string U = "user32.dll", G = "gdi32.dll";
    [StructLayout(LayoutKind.Sequential)] struct PAINTSTRUCT { public nint Dc; public int Erase; public RECT Paint; public int A, B; public fixed byte R[32]; }
    [LibraryImport(U)] private static partial nint GetDC(nint h);
    [LibraryImport(U)] private static partial int ReleaseDC(nint h, nint dc);
    [LibraryImport(G)] private static partial nint CreateCompatibleDC(nint dc);
    [LibraryImport(G)] private static partial int DeleteDC(nint dc);
    [LibraryImport(G)] private static partial nint CreateDIBSection(nint dc, int* bi, uint use, out uint* bits, nint s, uint o);
    [LibraryImport(G)] private static partial nint SelectObject(nint dc, nint o);
    [LibraryImport(G)] private static partial int DeleteObject(nint o);
    [LibraryImport(G)] private static partial int BitBlt(nint d, int x, int y, int w, int h, nint s, int sx, int sy, uint op);
    [LibraryImport(G)] private static partial nint CreateSolidBrush(int c);
    [LibraryImport(G, StringMarshalling = StringMarshalling.Utf16)] private static partial nint CreateFontW(int h, int w, int e, int o, int weight, uint i, uint u, uint s, uint cs, uint op, uint cp, uint q, uint pf, string face);
    [LibraryImport(G)] private static partial int SetTextColor(nint dc, int c);
    [LibraryImport(G)] private static partial int SetBkMode(nint dc, int m);
    [LibraryImport(U)] private static partial int FillRect(nint dc, in RECT r, nint b);
    [LibraryImport(U, StringMarshalling = StringMarshalling.Utf16)] private static partial int DrawTextW(nint dc, string s, int n, ref RECT r, uint f);
    [LibraryImport(U)] private static partial nint BeginPaint(nint h, out PAINTSTRUCT p);
    [LibraryImport(U)] private static partial int EndPaint(nint h, in PAINTSTRUCT p);
    [LibraryImport(U)] private static partial int InvalidateRect(nint h, nint r, int erase);
    [LibraryImport(U)] private static partial int GetSystemMetrics(int i);
    [LibraryImport(U)] private static partial nint SetCapture(nint h);
    [LibraryImport(U)] private static partial int ReleaseCapture();
    [LibraryImport(U)] private static partial nint LoadCursorW(nint i, nint n);
    [LibraryImport(U)] private static partial nint SetCursor(nint c);
    [LibraryImport(U)] private static partial int SetCursorPos(int x, int y);
    [LibraryImport(U)] private static partial void mouse_event(uint f, int x, int y, int d, nuint e);
    [LibraryImport(U)] private static partial void keybd_event(byte vk, byte scan, uint f, nuint e);
    [LibraryImport(U)] private static partial int GetLastInputInfo(uint* i);
    [LibraryImport(U)] private static partial int EnumWindows(delegate* unmanaged<nint, nint, int> f, nint l);
    [LibraryImport(U)] private static partial int EnumChildWindows(nint h, delegate* unmanaged<nint, nint, int> f, nint l);
    [LibraryImport(U)] private static partial int IsWindowVisible(nint h);
    [LibraryImport(U)] private static partial int DestroyWindow(nint h);
    [LibraryImport(U)] private static partial int SetWindowDisplayAffinity(nint h, uint a);
    [LibraryImport(U)] private static partial int SetLayeredWindowAttributes(nint h, uint key, byte alpha, uint f);
    [LibraryImport("dwmapi.dll")] private static partial int DwmGetWindowAttribute(nint h, int a, void* v, int n);
    [LibraryImport("dwmapi.dll")] private static partial int DwmFlush();

    const string Cls = "FastClip.LongShot", FrameCls = "FastClip.LongShotFrame", PickCls = "FastClip.LongShotPick";
    const uint WM_DONE = 0x8000 + 1, WM_RESULT = 0x8000 + 2, WM_REDRAW = 0x8000 + 3;
    const int Blue = 0xE8893A, Green = 0x6FBF3F, Amber = 0x2FA5F5, Dark = 0x2B2624, Ink = 0xF2F0EE; // цвета GDI: BGR

    static RECT _region; static nint _panel; static volatile int _auto, _finish; static volatile bool _lost;
    static string _status = "", _out = ""; static Pixels? _result; static nint _font; static double _k = 1;
    static uint _hide = 0x11; // рамка и панель не попадают в снимки экрана; --visible показывает их для проверки вида
    static readonly List<nint> Frames = [];

    public static int Run(string[] args)
    {
        string? Opt(string n) { int i = Array.IndexOf(args, n); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        nint other = FindWindowW(Cls, null); if (other != 0) { PostMessageW(other, WM_DONE, 0, 0); return 0; } // та же клавиша ещё раз: готово
        if (FindWindowW(PickCls, null) != 0) return 0;
        Log.File = Path.Combine(Paths.Data(args), "fastclip.log"); _out = Opt("--out") ?? ""; if (args.Contains("--visible")) _hide = 0; if (args.Contains("--frames") && _out.Length > 0) _seen = [];
        try
        {
            var r = Opt("--rect") is { } s && s.Split(',').Select(int.Parse).ToArray() is [var x, var y, var w, var h] ? new RECT { L = x, T = y, R = x + w, B = y + h } : Pick();
            if (r.R - r.L < 60 || r.B - r.T < 60) return 0;
            _region = r;
            int go = Array.IndexOf(["", "up", "down", "left", "right"], Opt("--go") ?? "");
            return Live(go);
        }
        catch (Exception e) { Log.Write("длинный снимок: " + e); return 1; }
    }

    // ---------- картинка в памяти ----------

    sealed class Bitmap : IDisposable
    {
        public readonly nint Dc; public readonly uint* Bits; public readonly int W, H; readonly nint _bmp, _old;
        public Bitmap(int w, int h)
        {
            W = w; H = h; nint s = GetDC(0); Dc = CreateCompatibleDC(s); ReleaseDC(0, s);
            int* bi = stackalloc int[11]; new Span<int>(bi, 11).Clear(); bi[0] = 40; bi[1] = w; bi[2] = -h; bi[3] = 1 | 32 << 16;
            _bmp = CreateDIBSection(Dc, bi, 0, out Bits, 0, 0); if (_bmp == 0) throw new OutOfMemoryException("Снимок экрана"); _old = SelectObject(Dc, _bmp);
        }
        public void Grab(int x, int y) { nint s = GetDC(0); BitBlt(Dc, 0, 0, W, H, s, x, y, 0xCC0020); ReleaseDC(0, s); }
        public Span<uint> Px => new(Bits, W * H);
        public void Dispose() { SelectObject(Dc, _old); DeleteObject(_bmp); DeleteDC(Dc); }
    }

    static void Fill(nint dc, RECT r, int color) { nint b = CreateSolidBrush(color); FillRect(dc, r, b); DeleteObject(b); }
    static void Text(nint dc, string s, RECT r, int color, uint how) { nint o = SelectObject(dc, _font); SetBkMode(dc, 1); SetTextColor(dc, color); DrawTextW(dc, s, s.Length, ref r, how | 0x20 | 4 | 0x800 /* одна строка, по центру высоты, без & */); SelectObject(dc, o); }
    static void Class(string name, delegate* unmanaged<nint, uint, nuint, nint, nint> proc) { fixed (char* n = name) { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = proc, Name = n }; RegisterClassExW(c); } }
    static void Scale(RECT r) { GetDpiForMonitor(MonitorFromPoint(new() { X = (r.L + r.R) / 2, Y = (r.T + r.B) / 2 }, 2), 0, out uint d, out _); _k = Math.Max(1, d / 96.0); if (_font != 0) DeleteObject(_font); _font = CreateFontW((int)(-14 * _k), 0, 0, 0, 500, 0, 0, 0, 1, 0, 0, 5, 0, "Segoe UI"); }

    // ---------- выбор ----------

    static readonly List<(RECT r, List<RECT> kids, nint h)> Wins = [];
    static RECT _hot, _screen; static POINT _down; static bool _drag, _press, _picked; static Bitmap _bright = null!, _dim = null!, _back = null!;

    static bool Has(RECT r, POINT p) => p.X >= r.L && p.X < r.R && p.Y >= r.T && p.Y < r.B;
    static RECT Cut(RECT a, RECT b) => new() { L = Math.Max(a.L, b.L), T = Math.Max(a.T, b.T), R = Math.Min(a.R, b.R), B = Math.Min(a.B, b.B) };

    [UnmanagedCallersOnly] static int OnWindow(nint h, nint l)
    {
        int cloaked = 0; DwmGetWindowAttribute(h, 14, &cloaked, 4); RECT r;
        if (IsWindowVisible(h) == 0 || IsIconic(h) || cloaked != 0 || ClassName(h) is "Progman" or "WorkerW") return 1;
        if (DwmGetWindowAttribute(h, 9 /* рамка без тени */, &r, sizeof(RECT)) != 0) GetWindowRect(h, out r);
        r = Cut(r, _screen); if (r.R - r.L < 60 || r.B - r.T < 60) return 1;
        Wins.Add((r, [], h)); EnumChildWindows(h, &OnChild, 0); return 1;
    }
    [UnmanagedCallersOnly] static int OnChild(nint h, nint l)
    {
        if (IsWindowVisible(h) == 0) return 1;
        GetWindowRect(h, out var r); r = Cut(r, Wins[^1].r); if (r.R - r.L >= 120 && r.B - r.T >= 120) Wins[^1].kids.Add(r);
        return 1;
    }

    /// <summary>Окно под указателем, а в нём самая мелкая часть: у браузера сама страница, у проводника список файлов.</summary>
    static RECT Under(POINT p)
    {
        foreach (var (r, kids, _) in Wins) if (Has(r, p)) { var best = r; foreach (var k in kids) if (Has(k, p) && (long)(k.R - k.L) * (k.B - k.T) < (long)(best.R - best.L) * (best.B - best.T)) best = k; return best; }
        return _screen;
    }

    static RECT Pick()
    {
        int x = GetSystemMetrics(76), y = GetSystemMetrics(77), w = GetSystemMetrics(78), h = GetSystemMetrics(79); _screen = new() { L = x, T = y, R = x + w, B = y + h };
        nint front = GetForegroundWindow(); EnumWindows(&OnWindow, 0);
        using var a = _bright = new(w, h); using var b = _dim = new(w, h); using var c = _back = new(w, h);
        a.Grab(x, y); var s = a.Px; var d = b.Px; for (int i = 0; i < s.Length; i++) d[i] = (s[i] >> 1) & 0x7F7F7F;
        GetCursorPos(out var at); _hot = Under(at); Scale(new() { L = at.X, T = at.Y, R = at.X, B = at.Y });
        Class(PickCls, &PickProc); nint win = CreateWindowExW(8 | 0x80, PickCls, "Длинный снимок", 0x80000000, x, y, w, h, 0, 0, 0, 0);
        ShowWindow(win, 5); SetForegroundWindow(win);
        while (!_picked && GetMessageW(out var m, 0, 0, 0) > 0) DispatchMessageW(m);
        // Вперёд выходит выбранное окно, а не прежнее: пока впереди программа администратора, Windows отбрасывает прокрутку даже для чужих окон.
        if (_hot.R > _hot.L) { var mid = new POINT { X = (_hot.L + _hot.R) / 2, Y = (_hot.T + _hot.B) / 2 }; foreach (var (r, _, own) in Wins) if (Has(r, mid)) { front = own; break; } }
        SetForegroundWindow(front); DestroyWindow(win); DwmFlush(); DwmFlush(); Thread.Sleep(60); // окно выбора не должно попасть в первый кадр
        return _hot;
    }

    [UnmanagedCallersOnly] static nint PickProc(nint h, uint m, nuint w, nint l)
    {
        POINT P() => new() { X = (short)(l & 0xFFFF) + _screen.L, Y = (short)(l >> 16 & 0xFFFF) + _screen.T };
        void Hot(RECT r) { if (r.L == _hot.L && r.T == _hot.T && r.R == _hot.R && r.B == _hot.B) return; _hot = r; InvalidateRect(h, 0, 0); }
        switch (m)
        {
            case 0x20: SetCursor(LoadCursorW(0, 32515 /* крест */)); return 1;
            case 0x14: return 1;
            case 0x201: _down = P(); _press = true; SetCapture(h); return 0;
            case 0x200:
                var p = P(); if (_press && Math.Abs(p.X - _down.X) + Math.Abs(p.Y - _down.Y) > 8) _drag = true;
                Hot(_drag ? new() { L = Math.Min(p.X, _down.X), T = Math.Min(p.Y, _down.Y), R = Math.Max(p.X, _down.X), B = Math.Max(p.Y, _down.Y) } : _press ? _hot : Under(p)); return 0;
            case 0x202: ReleaseCapture(); _press = false; if (_drag && (_hot.R - _hot.L < 60 || _hot.B - _hot.T < 60)) { _drag = false; return 0; } _picked = true; return 0;
            case 0x204: case 0x100 when w == 0x1B: case 0x10: _hot = default; _picked = true; return 0;
            case 0x0F:
                nint dc = BeginPaint(h, out var ps); int W = _back.W, H = _back.H, x = _hot.L - _screen.L, y = _hot.T - _screen.T, cw = _hot.R - _hot.L, ch = _hot.B - _hot.T, t = (int)(3 * _k);
                BitBlt(_back.Dc, 0, 0, W, H, _dim.Dc, 0, 0, 0xCC0020); Fill(_back.Dc, new() { L = x - t, T = y - t, R = x + cw + t, B = y + ch + t }, Blue); BitBlt(_back.Dc, x, y, cw, ch, _bright.Dc, x, y, 0xCC0020);
                GetCursorPos(out var c); var mi = new MONITORINFO { Size = 40 }; GetMonitorInfoW(MonitorFromPoint(c, 2), ref mi); int mid = (mi.Work.L + mi.Work.R) / 2 - _screen.L, tw = (int)(330 * _k), top = mi.Work.T - _screen.T + (int)(18 * _k);
                var box = new RECT { L = mid - tw, T = top, R = mid + tw, B = top + (int)(38 * _k) }; Fill(_back.Dc, box, Dark); Text(_back.Dc, "Щёлкните окно или обведите область, которую нужно прокрутить.  Esc — отмена", box, Ink, 1);
                BitBlt(dc, 0, 0, W, H, _back.Dc, 0, 0, 0xCC0020); EndPaint(h, ps); return 0;
        }
        return DefWindowProcW(h, m, w, l);
    }

    // ---------- съёмка ----------

    static readonly (string text, int width)[] Buttons = [("↑", 34), ("↓", 34), ("←", 34), ("→", 34), ("Готово", 78), ("Отмена", 78)];
    static int PanelW => (int)(_k * (300 + Buttons.Sum(b => b.width + 4) + 8)); static int PanelH => (int)(_k * 42);
    static RECT ButtonAt(int i) { double x = 300; for (int j = 0; j < i; j++) x += Buttons[j].width + 4; return new() { L = (int)(x * _k), T = (int)(6 * _k), R = (int)((x + Buttons[i].width) * _k), B = PanelH - (int)(6 * _k) }; }

    static int Live(int go)
    {
        var r = _region; Scale(r); Class(FrameCls, &FrameProc); Class(Cls, &PanelProc); int t = (int)(3 * _k);
        foreach (var f in new RECT[] { new() { L = r.L - t, T = r.T - t, R = r.R + t, B = r.T }, new() { L = r.L - t, T = r.B, R = r.R + t, B = r.B + t }, new() { L = r.L - t, T = r.T, R = r.L, B = r.B }, new() { L = r.R, T = r.T, R = r.R + t, B = r.B } })
        {
            nint h = CreateWindowExW(8 | 0x80 | 0x20 | 0x80000 | 0x8000000, FrameCls, null, 0x80000000, f.L, f.T, f.R - f.L, f.B - f.T, 0, 0, 0, 0); // поверх всех, насквозь для мыши, без фокуса
            SetLayeredWindowAttributes(h, 0, 255, 2); SetWindowDisplayAffinity(h, _hide); ShowWindow(h, 4); Frames.Add(h);
        }
        var mi = new MONITORINFO { Size = 40 }; GetMonitorInfoW(MonitorFromPoint(new() { X = (r.L + r.R) / 2, Y = (r.T + r.B) / 2 }, 2), ref mi); int gap = t + (int)(6 * _k);
        int y = r.B + gap + PanelH <= mi.Work.B ? r.B + gap : r.T - gap - PanelH >= mi.Work.T ? r.T - gap - PanelH : r.B - PanelH - gap, x = Math.Clamp((r.L + r.R - PanelW) / 2, mi.Work.L, Math.Max(mi.Work.L, mi.Work.R - PanelW));
        _status = "Прокрутите в любую сторону"; _auto = Math.Max(0, go);
        _panel = CreateWindowExW(8 | 0x80 | 0x8000000, Cls, "Длинный снимок", 0x80000000, x, y, PanelW, PanelH, 0, 0, 0, 0);
        SetWindowDisplayAffinity(_panel, _hide); ShowWindow(_panel, 4); // панель не видна на снимках, даже если лежит поверх области
        RegisterHotKey(_panel, 1, 0x4000, 0x1B); RegisterHotKey(_panel, 2, 0x4000, 0x0D);
        new Thread(() => { try { Shoot(go > 0); } catch (Exception e) { Log.Write("длинный снимок: " + e); _result = null; } PostMessageW(_panel, WM_RESULT, 0, 0); }) { IsBackground = true, Priority = ThreadPriority.AboveNormal }.Start();
        while (GetMessageW(out var m, 0, 0, 0) > 0) { TranslateMessage(m); DispatchMessageW(m); }
        return _result is null && _finish != 2 ? 1 : 0;
    }

    static void Say(string s, bool lost = false) { if (s == _status && lost == _lost) return; bool color = lost != _lost; _status = s; _lost = lost; PostMessageW(_panel, WM_REDRAW, color ? 1u : 0u, 0); }

    static Stitcher _s = null!; static Bitmap _cam = null!; static uint[] _shown = []; static long _lostAt;

    static void Shoot(bool auto)
    {
        int w = _region.R - _region.L, h = _region.B - _region.T; _s = new(w, h); using var cam = _cam = new(w, h);
        Frame();
        while (_finish == 0 && !_s.Full) { if (_auto != 0) { Auto(_auto); if (auto) _finish = 1; } else if (!Frame()) Thread.Sleep(5); }
        if (_finish == 2) return;
        if (_seen is { } seen) { using var z = new System.IO.Compression.DeflateStream(File.Create(_out + ".frames"), System.IO.Compression.CompressionLevel.Fastest); z.Write(MemoryMarshal.AsBytes<int>(new[] { w, h })); foreach (var f in seen) z.Write(MemoryMarshal.AsBytes<uint>(f)); }
        Say("Собираю снимок…"); var p = _s.Finish(); _s = null!;
        if (_out.Length > 0) File.WriteAllBytes(_out, Wic.Encode(p, false));
        _result = p;
    }

    static bool _again; static Stitcher.Step _step; static List<uint[]>? _seen; // --frames: кадры для разбора ошибок склейки
    /// <summary>Снимает область. false: на экране ничего не изменилось.</summary>
    static bool Frame()
    {
        DwmFlush(); _cam.Grab(_region.L, _region.T); var px = _cam.Px; for (int i = 0; i < px.Length; i++) px[i] |= 0xFF000000;
        bool same = px.SequenceEqual(_shown);
        if (same && !_again) { Tell(); return false; }
        _again = !same; if (!same) _shown = px.ToArray(); // повтор кадра говорит склейке, что картинка устоялась
        _seen?.Add(_shown); _step = _s.Add(_shown); Tell(); return !same;
    }

    static void Tell()
    {
        long now = Environment.TickCount64; if (_step != Stitcher.Step.Lost) _lostAt = 0; else if (_lostAt == 0) _lostAt = now;
        if (_lostAt != 0 && now - _lostAt > 400) Say("Слишком быстро, вернитесь немного назад", true);
        else if (_s.Width != _s.W || _s.Height != _s.H) Say($"{_s.Width} × {_s.Height}");
        else if (_lost) Say("Прокрутите в любую сторону");
    }

    // ---------- прокрутка самой программой ----------

    static void Wheel(int dir, int ticks, bool shift)
    {
        bool side = dir > 2; int d = dir is 1 or 4 ? 120 : -120; if (side && shift) d = dir == 3 ? 120 : -120;
        if (side && shift) keybd_event(0x10, 0x2A, 0, 0);
        for (int i = 0; i < ticks; i++) mouse_event(side && !shift ? 0x1000u : 0x800u, 0, 0, d, 0);
        if (side && shift) { Thread.Sleep(30); keybd_event(0x10, 0x2A, 2, 0); }
    }

    /// <summary>Ждёт, пока плавная прокрутка остановится, и отдаёт склейке все кадры по пути.</summary>
    static void Settle()
    {
        long t0 = Environment.TickCount64, last = t0; bool any = false;
        while (_finish == 0) { if (Frame()) { any = true; last = Environment.TickCount64; } long now = Environment.TickCount64; if (now - last > (any ? 110 : 260) || now - t0 > 2500) break; Thread.Sleep(4); }
        Frame();
    }

    /// <summary>Время последнего ввода. Если после прокрутки оно прежнее, Windows её отбросила: впереди программа, запущенная от администратора. Ошибки при этом нет.</summary>
    static uint LastInput() { uint* i = stackalloc uint[2]; i[0] = 8; GetLastInputInfo(i); return i[1]; }

    static void Auto(int dir)
    {
        uint before = LastInput();
        var c = new POINT { X = (_region.L + _region.R) / 2, Y = (_region.T + _region.B) / 2 }; SetCursorPos(c.X, c.Y); Thread.Sleep(60); Settle();
        int ticks = 1, idle = 0, lost = 0; bool shift = false, went = false;
        while (_auto == dir && _finish == 0 && !_s.Full)
        {
            GetCursorPos(out var at); if (Math.Abs(at.X - c.X) + Math.Abs(at.Y - c.Y) > 12) break; // человек взялся за мышь
            var a = _s.At; Wheel(dir, ticks, shift); Settle(); var b = _s.At; int d = dir > 2 ? Math.Abs(b.x - a.x) : Math.Abs(b.y - a.y);
            if (_step == Stitcher.Step.Lost) { if (++lost > 4) break; Wheel(dir switch { 1 => 2, 2 => 1, 3 => 4, _ => 3 }, ticks, shift); Settle(); ticks = Math.Max(1, ticks / 2); continue; }
            if (d == 0) { idle++; if (dir > 2 && !shift && !went && idle == 2) { shift = true; idle = 0; } else if (idle >= 3) break; else Thread.Sleep(250); continue; } // конец или страница ещё догружается
            idle = lost = 0; went = true; int view = dir > 2 ? _s.View.w : _s.View.h;
            ticks = Math.Clamp((int)(view * 0.55 * ticks / d), 1, Math.Min(12, ticks * 3));
        }
        if (!went && LastInput() == before) Say("Прокрутите сами: окно администратора");
        if (_auto == dir) _auto = 0; PostMessageW(_panel, WM_REDRAW, 0, 0);
    }

    [UnmanagedCallersOnly] static nint FrameProc(nint h, uint m, nuint w, nint l)
    {
        if (m == 0x14) { GetWindowRect(h, out var r); Fill((nint)w, new() { R = r.R - r.L, B = r.B - r.T }, _lost ? Amber : Green); return 1; }
        return DefWindowProcW(h, m, w, l);
    }

    [UnmanagedCallersOnly] static nint PanelProc(nint h, uint m, nuint w, nint l)
    {
        switch (m)
        {
            case 0x21: return 3; // щелчок по панели не забирает фокус у снимаемого окна
            case 0x14: return 1;
            case 0x20: SetCursor(LoadCursorW(0, 32512)); return 1;
            case 0x201:
                var p = new POINT { X = (short)(l & 0xFFFF), Y = (short)(l >> 16 & 0xFFFF) };
                for (int i = 0; i < Buttons.Length; i++) if (Has(ButtonAt(i), p)) { if (i < 4) _auto = _auto == i + 1 ? 0 : i + 1; else _finish = i == 4 ? 1 : 2; InvalidateRect(h, 0, 0); }
                return 0;
            case 0x312: _finish = w == 2 ? 1 : 2; return 0;
            case WM_DONE: _finish = 1; return 0;
            case WM_REDRAW: InvalidateRect(h, 0, 0); if (w != 0) foreach (var f in Frames) InvalidateRect(f, 0, 1); return 0;
            case WM_RESULT:
                try { if (_result is { } res && _out.Length == 0 && !Clipboard.Write(h, 0, [(8 /* CF_DIB */, Dib.Build(res, false))], own: false)) { Log.Write("длинный снимок: буфер занят"); _result = null; } }
                catch (Exception e) { Log.Write("длинный снимок: " + e); _result = null; }
                if (_result is null && _finish != 2) MessageBoxW(h, "Не удалось сохранить длинный снимок. Подробности в журнале fastclip.log", "FastClip", 0x30);
                PostQuitMessage(0); return 0;
            case 0x0F:
                nint dc = BeginPaint(h, out var ps);
                using (var b = new Bitmap(PanelW, PanelH))
                {
                    Fill(b.Dc, new() { R = PanelW, B = PanelH }, Dark); Text(b.Dc, _status, new() { L = (int)(14 * _k), T = 0, R = (int)(294 * _k), B = PanelH }, _lost ? Amber : Ink, 0);
                    for (int i = 0; i < Buttons.Length; i++) { var q = ButtonAt(i); Fill(b.Dc, q, i == 4 ? Blue : i < 4 && _auto == i + 1 ? Green : 0x453E3A); Text(b.Dc, Buttons[i].text, q, Ink, 1); }
                    BitBlt(dc, 0, 0, PanelW, PanelH, b.Dc, 0, 0, 0xCC0020);
                }
                EndPaint(h, ps); return 0;
        }
        return DefWindowProcW(h, m, w, l);
    }
}
