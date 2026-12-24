using System.Diagnostics; using System.Runtime.InteropServices; using System.Text; using FastClip; using static FastClip.Win32;
/// Проверка захвата в отдельной оконной станции: у неё свой буфер обмена, пользовательский не затрагивается.
static unsafe class Station {
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateWindowStationW(string? n, uint f, uint a, nint s);
  [DllImport("user32.dll")] static extern nint GetProcessWindowStation(); [DllImport("user32.dll")] static extern bool SetProcessWindowStation(nint h);
  [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern nint CreateDesktopW(string n, nint d, nint m, uint f, uint a, nint s);
  [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetUserObjectInformationW(nint h, int i, StringBuilder b, int n, out int need);
  [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] struct SI { public int cb; public string? r; public string? desk; public string? title; public int x, y, xs, ys, xc, yc, fill, flags; public short show, cb2; public nint r2, i, o, e; }
  [StructLayout(LayoutKind.Sequential)] struct PI { public nint p, t; public int pid, tid; }
  [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CreateProcessW(string? app, StringBuilder cmd, nint a, nint b, bool inh, uint f, nint env, string? dir, ref SI si, out PI pi);
  static string Name(nint h) { var b = new StringBuilder(256); GetUserObjectInformationW(h, 2, b, 512, out _); return b.ToString(); }

  public static int Launch(string agent) {
    uint before = GetClipboardSequenceNumber(); nint old = GetProcessWindowStation(), ws = CreateWindowStationW(null, 0, 0x37F, 0);
    if (ws == 0) { Console.WriteLine("CreateWindowStation " + Marshal.GetLastWin32Error()); return 1; }
    SetProcessWindowStation(ws); nint d = CreateDesktopW("FastClipTest", 0, 0, 0, 0x10000000, 0); int err = Marshal.GetLastWin32Error(); SetProcessWindowStation(old);
    if (d == 0) { Console.WriteLine("CreateDesktop " + err); return 1; }
    string desk = Name(ws) + "\\FastClipTest", dir = Path.Combine(Path.GetTempPath(), "fastclip-station-" + Environment.ProcessId), log = dir + ".txt"; Directory.CreateDirectory(dir);
    int Start(string cmd) { var si = new SI { cb = Marshal.SizeOf<SI>(), desk = desk }; if (!CreateProcessW(null, new StringBuilder(cmd), 0, 0, false, 0x08000000, 0, null, ref si, out var pi)) throw new Exception("CreateProcess " + Marshal.GetLastWin32Error()); return pi.pid; }
    int a = Start($"\"{agent}\" --data \"{dir}\" --no-ui"); Thread.Sleep(2500);
    var ap = Process.GetProcessById(a); int c = Start($"\"{Environment.ProcessPath}\" station-child \"{dir}\" \"{log}\""); var cp = Process.GetProcessById(c);
    if (!cp.WaitForExit(90000)) { Console.WriteLine("child timeout"); cp.Kill(); }
    Console.WriteLine(File.Exists(log) ? File.ReadAllText(log) : "no child log");
    if (!ap.WaitForExit(8000)) { ap.Refresh(); Console.WriteLine("agent did not quit"); ap.Kill(); }
    Console.WriteLine("agent log:\n" + (File.Exists(Path.Combine(dir, "fastclip.log")) ? File.ReadAllText(Path.Combine(dir, "fastclip.log")) : "none"));
    Console.WriteLine($"user clipboard sequence before {before}, after {GetClipboardSequenceNumber()}");
    Thread.Sleep(300); try { Directory.Delete(dir, true); File.Delete(log); } catch (IOException e) { Console.WriteLine(e.Message); }
    return 0; }

  static nint _hwnd; static string _late = "";
  [UnmanagedCallersOnly] static nint Proc(nint h, uint m, nuint w, nint l) {
    if (m == 0x305) { Thread.Sleep(1000); SetClipboardData((uint)w, Mem(Encoding.Unicode.GetBytes(_late + "\0"))); return 0; } return DefWindowProcW(h, m, w, l); }
  static nint Mem(byte[] d) { nint h = GlobalAlloc(2, (nuint)d.Length); d.CopyTo(new Span<byte>(GlobalLock(h), d.Length)); GlobalUnlock(h); return h; }
  static void Put(params (uint f, byte[]? d)[] items) { for (int i = 0; !OpenClipboard(_hwnd); i++) { if (i > 300) throw new Exception("clipboard stays locked"); Pump(10); } EmptyClipboard(); foreach (var (f, d) in items) SetClipboardData(f, d is null ? 0 : Mem(d)); CloseClipboard(); }
  [DllImport("user32.dll")] static extern bool PeekMessageW(out MSG m, nint h, uint a, uint b, uint r);
  static void Pump(int ms) { long t = Environment.TickCount64 + ms; do { while (PeekMessageW(out var m, 0, 0, 0, 1)) DispatchMessageW(m); Thread.Sleep(2); } while (Environment.TickCount64 < t); }

  public static int Child(string dir, string log) {
    if (Name(GetProcessWindowStation()).Equals("WinSta0", StringComparison.OrdinalIgnoreCase)) return 99; // никогда не трогаем буфер пользователя
    var o = new StringBuilder(); int bad = 0; void Ok(bool c, string n) { if (!c) bad++; o.AppendLine((c ? "ok   " : "FAIL ") + n); }
    try {
      fixed (char* n = "StationWriter") { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = &Proc, Name = n }; RegisterClassExW(c); }
      _hwnd = CreateWindowExW(0, "StationWriter", null, 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0);
      using var s = new Store(dir, true); byte[] U(string x) => Encoding.Unicode.GetBytes(x + "\0"); uint F(string x) => RegisterClipboardFormatW(x);
      int N0 = s.Ids(default).Length; int N() => s.Ids(default).Length - N0; /* в станции могло остаться содержимое прошлого запуска */ ClipRow Last() => s.Row(s.Ids(default)[^1])!;
      bool Wait(int count, int ms = 4000) { long t = Environment.TickCount64 + ms; while (N() < count) { if (Environment.TickCount64 > t) return false; Pump(10); } return N() == count; }
      Put((13, U("Первая запись"))); Ok(Wait(1) && s.ReadText(Last().Id) == "Первая запись", "WM_CLIPBOARDUPDATE и текст");
      Put((13, U("жирный")), (F("HTML Format"), Encoding.UTF8.GetBytes("<b>жирный</b>\0")), (F("Rich Text Format"), Encoding.ASCII.GetBytes("{\\rtf1 x}\0"))); Ok(Wait(2) && s.Read(Last().Id, Part.Html) is not null && s.Read(Last().Id, Part.Rtf) is not null, "HTML и RTF");
      var p = new Pixels(400, 300, new byte[480000], false); for (int i = 0; i < p.Bgra.Length; i++) p.Bgra[i] = i % 4 == 3 ? (byte)255 : (byte)(i / 977);
      Put((8, Dib.Build(p, false))); Ok(Wait(3) && s.ReadImage(Last().Id)!.Bgra.AsSpan().SequenceEqual(p.Bgra), "картинка точка в точку"); long imgId = Last().Id;
      var q = new Pixels(64, 64, new byte[16384], true); for (int i = 0; i < q.Bgra.Length; i++) q.Bgra[i] = i % 4 == 3 ? (byte)(1 + i / 65) : (byte)(i % 251); Put((F("PNG"), Wic.Encode(q, false))); Ok(Wait(4) && Last().Flags.HasFlag(ClipFlags.Alpha), "прозрачный PNG");
      Put((15, [20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. Encoding.Unicode.GetBytes("C:\\папка\\файл.txt\0\0")])); Ok(Wait(5) && Last().Kind == ClipKind.Files, "файлы");
      Put((13, U("пароль1")), (F("ExcludeClipboardContentFromMonitorProcessing"), [1])); Pump(500); Put((13, U("пароль2")), (F("CanIncludeInClipboardHistory"), [0, 0, 0, 0])); Pump(500); Put((13, U("пароль3")), (F("Clipboard Viewer Ignore"), [1])); Pump(500); Ok(N() == 5, "пароли не сохраняются");
      OpenClipboard(_hwnd); EmptyClipboard(); CloseClipboard(); Pump(8); Put((13, U("из Excel"))); Ok(Wait(6), "очистка, пауза 8 мс, данные");
      for (int i = 0; i < 60; i++) { Put((13, U("быстрая копия " + i))); Pump(60); } Ok(Wait(66), "60 копий подряд по 60 мс, записано " + (N() - 6)); int B = N();
      Put((13, U("Первая запись"))); Pump(600); Ok(N() == B && Last().Copies == 2 && Last().Preview == "Первая запись", "повтор поднялся наверх");
      _late = "отложенные данные"; Put((13, null)); Ok(Wait(B + 1, 6000) && s.ReadText(Last().Id) == _late, "отложенная выдача через 1 с");
      bool w = Clipboard.Write(_hwnd, imgId, Clipboard.Formats(s, s.Row(imgId)!, false)); Pump(600); Ok(w && N() == B + 1, "своя запись не попадает в историю");
      var back = new RawClip(); OpenClipboard(0); nint hd = GetClipboardData(8); var bytes = new ReadOnlySpan<byte>(GlobalLock(hd), (int)GlobalSize(hd)).ToArray(); GlobalUnlock(hd); CloseClipboard(); Ok(Dib.Parse(bytes)!.Bgra.AsSpan().SequenceEqual(p.Bgra), "картинка вернулась в буфер без изменений");
      long first = s.Ids(default)[N0]; nint a = Ipc.Agent(dir); Ipc.SendMany(dir, Ipc.Pin, [first]); Ipc.SendMany(dir, Ipc.Delete, [imgId]); Ok(Ipc.SendSetting(dir, "muted", "x.exe"), "WM_COPYDATA"); Pump(400); Ok(s.Ids(new(Pinned: true)).SequenceEqual([first]) && N() == B && s.Get("muted") == "x.exe", "избранное, удаление, настройка");
      var two = s.Ids(default)[^2..]; Ok(Ipc.SendMany(dir, Ipc.Delete, two), "пачка: сообщение"); Pump(400); Ok(N() == B - 2, "пачка удалена"); Ipc.SendMany(dir, Ipc.Undelete, two); Pump(400); Ok(N() == B, "пачка возвращена");
      // .NET пишет буфер в два шага и между ними не отвечает: обещание, потом данные. Читатель не должен держать буфер запертым
      fixed (char* n = "CLIPBRDWNDCLASS") { var c = new WNDCLASSEXW { Size = (uint)sizeof(WNDCLASSEXW), Proc = &Proc, Name = n }; RegisterClassExW(c); }
      nint main = _hwnd; _hwnd = CreateWindowExW(0, "CLIPBRDWNDCLASS", null, 0x80000000, 0, 0, 0, 0, 0, 0, 0, 0); _late = "обещание";
      Put((F("DataObject"), BitConverter.GetBytes((long)_hwnd)), (13, null)); Thread.Sleep(150); int tries = 0; while (!OpenClipboard(_hwnd) && tries < 100) { tries++; Thread.Sleep(10); }
      EmptyClipboard(); SetClipboardData(F("DataObject"), Mem(new byte[8])); SetClipboardData(13, Mem(U("снимок .NET"))); CloseClipboard(); var sw = Stopwatch.StartNew(); while (N() < B + 1 && sw.ElapsedMilliseconds < 3000) Thread.Sleep(5);
      Ok(tries < 5 && N() == B + 1 && Last().Preview == "снимок .NET", $"запись .NET в два шага: повторов {tries}, в истории через {sw.ElapsedMilliseconds} мс"); B++; _hwnd = main;
      var big = new Pixels(3840, 2160, new byte[3840 * 2160 * 4], false); for (int i = 0; i < big.Bgra.Length; i++) big.Bgra[i] = i % 4 == 3 ? (byte)255 : (byte)(i / 977 ^ i / 15360);
      byte[] shot = Dib.Build(big, false), shotPng = Wic.Encode(big, false); Put((8, shot), (F("PNG"), shotPng)); sw.Restart(); Ok(Wait(B + 1), $"снимок 4K, как у ShareX: в истории через {sw.ElapsedMilliseconds} мс"); B++;
      var tall = new Pixels(300, 2600, new byte[300 * 2600 * 4], false); for (int i = 0; i < tall.Bgra.Length; i++) tall.Bgra[i] = i % 4 == 3 ? (byte)255 : (byte)(i / 1201 ^ i / 7); Ok(Clipboard.Write(_hwnd, 0, [(8, Dib.Build(tall, false))], own: false) && Wait(B + 1) && s.ReadImage(Last().Id)!.Bgra.AsSpan().SequenceEqual(tall.Bgra), "длинный снимок попадает в историю"); B++;
      OpenClipboard(_hwnd); Pump(1500); EmptyClipboard(); SetClipboardData(13, Mem(U("после долгой блокировки " + Environment.ProcessId))); CloseClipboard(); Ok(Wait(B + 1), "буфер был заперт 1,5 с");
      var pr = Process.GetProcessesByName("FastClip").FirstOrDefault(x => x.Id != Environment.ProcessId); if (pr != null) o.AppendLine($"агент: private {pr.PrivateMemorySize64 >> 20} МБ, working set {pr.WorkingSet64 >> 20} МБ, CPU {pr.TotalProcessorTime.TotalMilliseconds:F0} мс");
      PostMessageW(a, Ipc.Quit, 0, 0);
    } catch (Exception e) { bad++; o.AppendLine("EXCEPTION " + e); PostMessageW(Ipc.Agent(dir), Ipc.Quit, 0, 0); }
    o.AppendLine($"ошибок: {bad}"); File.WriteAllText(log, o.ToString()); return bad; }
}
