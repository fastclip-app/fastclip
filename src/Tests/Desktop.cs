using System.Diagnostics; using System.Runtime.InteropServices; using FastClip; using static FastClip.Win32;
/// Агент и окно вместе на настоящем рабочем столе. Только когда за компьютером никого нет; любое чужое нажатие прерывает проверку.
static unsafe class Desktop {
  [StructLayout(LayoutKind.Sequential)] struct LII { public uint Size, Time; }
  [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LII l);
  [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
  [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, int d, nuint e);
  [DllImport("user32.dll")] static extern nint WindowFromPoint(POINT p);
  [DllImport("user32.dll")] static extern bool PrintWindow(nint h, nint dc, uint f);
  [DllImport("user32.dll")] static extern nint GetDC(nint h); [DllImport("user32.dll")] static extern int ReleaseDC(nint h, nint dc);
  [DllImport("gdi32.dll")] static extern nint CreateCompatibleDC(nint dc); [DllImport("gdi32.dll")] static extern nint SelectObject(nint dc, nint o); [DllImport("gdi32.dll")] static extern bool DeleteDC(nint dc); [DllImport("gdi32.dll")] static extern bool DeleteObject(nint o);
  [DllImport("gdi32.dll")] static extern nint CreateDIBSection(nint dc, int* bi, uint u, out byte* bits, nint s, uint o);
  [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(nint h, int a, out int v, int n);
  [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int s);
  static uint Last() { var l = new LII { Size = 8 }; GetLastInputInfo(ref l); return l.Time; }
  static uint _mine; sealed class Stop(string s) : Exception(s);
  static void Guard() { if (Last() > _mine + 40) throw new Stop("за компьютером кто-то есть, проверка прервана"); }
  static bool Hidden(nint h) { DwmGetWindowAttribute(h, 14, out int c, 4); GetWindowRect(h, out var r); return c != 0 || r.L < -20000; }
  static nint _target, _edit, _ui;
  static void Send(params (ushort vk, char ch, bool up)[] keys) {
    Guard(); nint f = GetForegroundWindow(); if (f != _target && f != _ui) throw new Stop("впереди чужое окно, клавиши не посылаю");
    var a = stackalloc INPUT[keys.Length]; for (int i = 0; i < keys.Length; i++) a[i] = new() { Type = 1, Key = new() { Vk = keys[i].vk, Scan = keys[i].ch != 0 ? keys[i].ch : (ushort)MapVirtualKeyW(keys[i].vk, 0), Flags = (keys[i].up ? 2u : 0) | (keys[i].ch != 0 ? 4u : 0) } };
    SendInput((uint)keys.Length, a, sizeof(INPUT)); Thread.Sleep(1); _mine = Math.Max((uint)Environment.TickCount, Last()); }
  static void Tap(ushort vk) => Send((vk, '\0', false), (vk, '\0', true));
  static ushort[] _keys = [];
  static void Hot() => Send([.. _keys.Select(k => (k, '\0', false)), .. _keys.Reverse().Select(k => (k, '\0', true))]);
  static void Click(nint h) { Guard(); GetCursorPos(out var old); GetWindowRect(h, out var r); var p = new POINT { X = r.L + 60, Y = r.B - 25 }; nint at = WindowFromPoint(p); if (at != h && GetAncestor(at, 2) != h) throw new Stop("окно-приёмник закрыто другим окном"); SetCursorPos(p.X, p.Y); mouse_event(2, 0, 0, 0, 0); mouse_event(4, 0, 0, 0, 0); Thread.Sleep(30); SetCursorPos(old.X, old.Y); Thread.Sleep(5); _mine = Math.Max((uint)Environment.TickCount, Last()); }
  static bool Until(Func<bool> f, int ms = 3000) { long t = Environment.TickCount64 + ms; while (!f()) { if (Environment.TickCount64 > t) return false; Thread.Sleep(1); } return true; }
  static void Shot(nint h, string file) { GetWindowRect(h, out var r); int w = r.R - r.L, hh = r.B - r.T; nint s = GetDC(0), dc = CreateCompatibleDC(s); int* bi = stackalloc int[10]; bi[0] = 40; bi[1] = w; bi[2] = -hh; bi[3] = 1 | 32 << 16; nint bmp = CreateDIBSection(dc, bi, 0, out byte* bits, 0, 0), o = SelectObject(dc, bmp); PrintWindow(h, dc, 2); var b = new ReadOnlySpan<byte>(bits, w * hh * 4).ToArray(); for (int i = 3; i < b.Length; i += 4) b[i] = 255; SelectObject(dc, o); DeleteObject(bmp); DeleteDC(dc); ReleaseDC(0, s); File.WriteAllBytes(file, Wic.Encode(new(w, hh, b, false), false)); }

  [UnmanagedCallersOnly] static nint Proc(nint h, uint m, nuint w, nint l) { if (m == 7 && _edit != 0) { SetFocus(_edit); return 0; } return DefWindowProcW(h, m, w, l); }
  [DllImport("user32.dll")] static extern nint SetFocus(nint h);
  static string EditText() { SendMessageTimeoutW(_edit, 0xE, 0, 0, 2, 2000, out nuint n); var b = new char[(int)n + 1]; fixed (char* p = b) SendMessageTimeoutW(_edit, 0xD, n + 1, (nint)p, 2, 2000, out _); return new string(b, 0, (int)n); }

  public static int Run(string exe, string dir, string shots) {
    long until = Environment.TickCount64 + 45 * 60_000; // ждём, пока за компьютером никого не будет и нет полноэкранного видео или игры
    while ((uint)Environment.TickCount - Last() < 150_000 || SHQueryUserNotificationState(out int st) != 0 || st != 5) { if (Environment.TickCount64 > until) { Console.WriteLine("пропуск: компьютер всё время занят"); return 2; } Thread.Sleep(1000); }
    _mine = Last(); int bad = 0; void Ok(bool c, string n) { if (!c) bad++; Console.WriteLine((c ? "ok   " : "FAIL ") + n); }
    nint front = GetForegroundWindow(); uint seq = GetClipboardSequenceNumber(); Directory.CreateDirectory(shots); Process? agent = null; Func<int> left = () => 0;
    using var ready = new ManualResetEventSlim();
    new Thread(() => { fixed (char* n = "FastClipDesktopTest") { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = &Proc, Name = n, Background = 6 }; RegisterClassExW(c); }
      _target = CreateWindowExW(8 | 0x80, "FastClipDesktopTest", "Проверка FastClip, закроется сама", 0x10C00000, 80, 80, 520, 220, 0, 0, 0, 0); _edit = CreateWindowExW(0, "EDIT", "", 0x50200004, 0, 0, 500, 130, _target, 0, 0, 0); SendMessageTimeoutW(_edit, 0xC5, 0, 0, 2, 100, out _); ready.Set();
      while (GetMessageW(out var m, 0, 0, 0) > 0) { TranslateMessage(m); DispatchMessageW(m); } }) { IsBackground = true }.Start(); ready.Wait();
    try {
      var others = Process.GetProcessesByName("FastClip.UI").Select(p => p.Id).ToHashSet(); Process[] Uis() => [.. Process.GetProcessesByName("FastClip.UI").Where(p => !others.Contains(p.Id))]; left = () => Uis().Length;
      Thread.Sleep(300); Click(_target); Ok(Until(() => GetForegroundWindow() == _target), "окно-приёмник впереди");
      var sw = Stopwatch.StartNew(); agent = Process.Start(new ProcessStartInfo(exe) { ArgumentList = { "--data", dir }, UseShellExecute = false })!;
      Ok(Until(() => Ipc.Agent(dir) != 0, 8000), $"агент запущен за {sw.ElapsedMilliseconds} мс");
      nint Ui() { foreach (var p in Uis()) { p.Refresh(); if (p.MainWindowHandle != 0) return p.MainWindowHandle; } return 0; }
      Ok(Until(() => (_ui = Ui()) != 0, 15000), $"окно создано за {sw.ElapsedMilliseconds} мс"); Thread.Sleep(2500);
      Ok(GetForegroundWindow() == _target && Hidden(_ui), "окно при запуске не появляется и фокус не забирает");
      using var s = new Store(dir, true); bool key = s.Get("hotkey.ok") == "1"; string hk = s.Get("hotkey"); Ok(key && hk.Length > 0, "при первом запуске выбрано свободное сочетание: " + hk); if (!key || hk.Length == 0) throw new Stop("горячей клавиши нет");
      var hp = hk.Split(','); int mod = int.Parse(hp[0]); _keys = [.. new (int bit, ushort vk)[] { (8, 0x5B), (2, 0x11), (1, 0x12), (4, 0x10) }.Where(x => (mod & x.bit) != 0).Select(x => x.vk), ushort.Parse(hp[1])];
      var show = new List<double>(); bool all = true;
      for (int i = 0; i < 12; i++) { sw.Restart(); Hot(); bool on = Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)); show.Add(sw.Elapsed.TotalMilliseconds); Thread.Sleep(120); if (!on) { all = false; break; } Tap(0x1B); all &= Until(() => GetForegroundWindow() == _target && Hidden(_ui)); Thread.Sleep(80); }
      Ok(all, "12 раз: клавиша открывает, Esc закрывает и возвращает фокус"); Console.WriteLine("     от нажатия до видимого окна, мс: " + string.Join(" ", show.Select(x => x.ToString("F0"))));
      Hot(); Until(() => GetForegroundWindow() == _ui); Thread.Sleep(150); foreach (char c in "clip") Send((0, c, false), (0, c, true)); Thread.Sleep(700); Shot(_ui, Path.Combine(shots, "desk-search.png")); Tap(0x1B); Thread.Sleep(150); Ok(GetForegroundWindow() == _ui, "первый Esc очищает поиск"); Tap(0x1B); Ok(Until(() => GetForegroundWindow() == _target), "второй закрывает");
      Hot(); Until(() => GetForegroundWindow() == _ui); Thread.Sleep(200); Click(_target); Ok(Until(() => Hidden(_ui)), "щелчок мимо окна скрывает его"); Thread.Sleep(150);
      RECT Rect() { GetWindowRect(_ui, out var r); return r; }
      void Pull(int x, int y, int dx, int dy) { Guard(); if (GetForegroundWindow() != _ui) throw new Stop("впереди чужое окно"); GetCursorPos(out var o); SetCursorPos(x, y); Thread.Sleep(40); mouse_event(2, 0, 0, 0, 0); for (int i = 1; i <= 10; i++) { Thread.Sleep(15); SetCursorPos(x + dx * i / 10, y + dy * i / 10); } Thread.Sleep(40); mouse_event(4, 0, 0, 0, 0); Thread.Sleep(60); SetCursorPos(o.X, o.Y); Thread.Sleep(10); _mine = Math.Max((uint)Environment.TickCount, Last()); }
      Hot(); Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)); Thread.Sleep(200); var r0 = Rect(); Console.WriteLine($"     окно: {r0.L},{r0.T} {r0.R - r0.L}x{r0.B - r0.T}");
      Pull(r0.L + 160, r0.T + 14, 140, 60); var r1 = Rect(); Ok(r1.L == r0.L + 140 && r1.T == r0.T + 60 && r1.R - r1.L == r0.R - r0.L, "окно двигается за заголовок");
      Pull(r1.R - 5, r1.B - 5, 60, -80); var r2 = Rect(); Ok(r2.R == r1.R + 60 && r2.B == r1.B - 80 && r2.L == r1.L && r2.T == r1.T, $"растягивается за угол: {r2.R - r2.L}x{r2.B - r2.T}");
      Tap(0x1B); Until(() => Hidden(_ui)); Thread.Sleep(150); Hot(); Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)); Thread.Sleep(150); Ok(Rect().Equals(r2) && s.Get("window").Length > 0, "место и размер запомнены"); Shot(_ui, Path.Combine(shots, "desk-moved.png"));
      ShowWindow(_ui, 3); Ok(Until(() => IsZoomed(_ui)), "разворачивается"); Thread.Sleep(200); Tap(0x1B); Ok(Until(() => Hidden(_ui)), "развёрнутое закрывается"); Thread.Sleep(150); Hot(); Ok(Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)) && IsZoomed(_ui), "и открывается развёрнутым"); Thread.Sleep(200); ShowWindow(_ui, 9); Thread.Sleep(300); Ok(Rect().Equals(r2), "обычный размер возвращается");
      PostMessageW(_ui, 0x112, 0xF020, 0); Ok(Until(() => Hidden(_ui)) && !IsIconic(_ui), "«свернуть» прячет окно"); Thread.Sleep(150); Hot(); Ok(Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)) && Rect().Equals(r2), "после этого открывается как было"); Thread.Sleep(150);
      Tap(0x1B); Until(() => GetForegroundWindow() == _target); Thread.Sleep(100);
      var row = s.Row(s.Ids(default)[^1])!; bool fromUser = row.Time > DateTimeOffset.UtcNow.AddMinutes(-3).ToUnixTimeMilliseconds();
      if (fromUser && row.Kind is ClipKind.Text or ClipKind.Link && GetClipboardSequenceNumber() == seq && row.Size < 20000) {
        // вставляем то, что и так лежит в буфере: содержимое пользователя остаётся на месте
        string want = s.ReadText(row.Id).Replace("\r\n", "\n").Replace('\r', '\n'); Hot(); Until(() => GetForegroundWindow() == _ui); Thread.Sleep(250); sw.Restart(); Tap(0x0D);
        bool got = Until(() => EditText().Length > 0); double ms = sw.Elapsed.TotalMilliseconds; Thread.Sleep(200); Ok(got && EditText().Replace("\r\n", "\n").Replace('\r', '\n') == want && GetForegroundWindow() == _target, $"Enter вставил текст в прежнее окно за {ms:F0} мс");
        Thread.Sleep(500); Ok(s.Ids(default)[^1] == row.Id, "вставка не создала новую запись"); }
      else Console.WriteLine($"     вставку пропускаю: в буфере не текст (захвачено: {fromUser}, вид {row.Kind})");
      var old = Uis()[0]; int pid = old.Id; Console.WriteLine($"     память: окно {old.PrivateMemorySize64 >> 20} МБ private, агент {Process.GetProcessById(agent.Id).PrivateMemorySize64 >> 20} МБ");
      old.Kill(); Ok(Until(() => Uis().Any(p => p.Id != pid) && (_ui = Ui()) != 0, 15000), "после сбоя окна агент поднял его снова"); Thread.Sleep(2500); Hot(); Ok(Until(() => GetForegroundWindow() == _ui && !Hidden(_ui)), "и оно открывается"); Ok(Rect().Equals(r2), "на том же месте"); Thread.Sleep(150); Tap(0x1B); Until(() => GetForegroundWindow() == _target);
    } catch (Stop e) { bad++; Console.WriteLine("СТОП: " + e.Message); } catch (Exception e) { bad++; Console.WriteLine("EXCEPTION " + e); }
    finally {
      nint a = Ipc.Agent(dir); if (a != 0) PostMessageW(a, Ipc.Quit, 0, 0);
      if (agent is not null) { bool q = agent.WaitForExit(16000); Ok(q && Until(() => left() == 0), "выход закрыл оба процесса"); if (!q) agent.Kill(); }
      SetForegroundWindow(front); PostMessageW(_target, 0x10, 0, 0); Console.WriteLine($"буфер: номер был {seq}, стал {GetClipboardSequenceNumber()}");
    }
    string log = Path.Combine(dir, "fastclip.log"); if (File.Exists(log)) Console.WriteLine("журнал:\n" + string.Join('\n', File.ReadLines(log).TakeLast(12))); Console.WriteLine($"ошибок: {bad}"); return bad; }
}
