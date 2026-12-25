using System.Diagnostics; using System.IO.Compression; using System.Net; using System.Security.Cryptography; using System.Text; using FastClip;
/// Обновление: свой сервер вместо GitHub (номер последней версии приходит перенаправлением, файлы тоже), замена файлов и откат.
static class Updating {
  sealed class Server : IDisposable {
    readonly HttpListener _l = new(); public readonly string Home; public string Dir = "", Version = ""; public readonly List<string> Asked = [];
    public Server() { int port = 0; for (var r = new Random(); port == 0;) { port = r.Next(20000, 60000); try { _l.Prefixes.Clear(); _l.Prefixes.Add($"http://localhost:{port}/"); _l.Start(); } catch (HttpListenerException) { port = 0; } } Home = $"http://localhost:{port}/r";
      new Thread(() => { while (_l.IsListening) try { var c = _l.GetContext(); string p = c.Request.Url!.AbsolutePath; lock (Asked) Asked.Add(p); var a = c.Response; string f = Path.Combine(Dir, Path.GetFileName(p));
        if (p == "/r/latest") { a.StatusCode = 302; a.RedirectLocation = Version.Length > 0 ? $"{Home}/tag/v{Version}" : Home; } else if (p.StartsWith("/r/download/v" + Version + "/") && File.Exists(f)) { a.StatusCode = 302; a.RedirectLocation = "/files/" + Path.GetFileName(p); }
        else if (p.StartsWith("/files/") && File.Exists(f)) { var b = File.ReadAllBytes(f); a.ContentLength64 = b.Length; a.OutputStream.Write(b); } else a.StatusCode = 404; a.Close(); } catch (Exception e) when (e is HttpListenerException or ObjectDisposedException or InvalidOperationException) { } }) { IsBackground = true }.Start(); }
    public void Dispose() => _l.Close(); }
  static void Sums(string dir) => File.WriteAllLines(Path.Combine(dir, "SHA256.txt"), Directory.GetFiles(dir).Where(f => !f.EndsWith("SHA256.txt")).Select(f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))).ToLower() + "  " + Path.GetFileName(f)));
  static bool Throws<T>(Action a) where T : Exception { try { a(); return false; } catch (T) { return true; } }
  static void Tree(string dir, params (string name, string text)[] files) { foreach (var (n, t) in files) { string p = Path.Combine(dir, n); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllText(p, t); } }
  static string Show(string dir) => string.Join(" ", Directory.GetFiles(dir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(dir, f)).Where(f => !f.StartsWith("update")).Order(StringComparer.Ordinal).Select(f => f.Replace('\\', '/') + "=" + File.ReadAllText(Path.Combine(dir, f))));

  public static void Run(string tmp, Action<bool, string> Ok) {
    Ok(Update.Parse("v1.2.3") == new Version(1, 2, 3) && Update.Parse("1.10.0") > Update.Parse("v1.9.9") && Update.Parse("v1.2") is null && Update.Parse("v2.0.0-beta") is null && Update.Parse("") is null, "номера версий");
    Ok(Update.HashFor(new string('a', 64) + "  x.zip\r\n" + new string('b', 64) + "  y.exe\r\n", "y.exe") is [0xBB, ..] && Update.HashFor("abc  y.exe", "y.exe") is null, "разбор SHA256.txt");
    string rel = Path.Combine(tmp, "rel"), dl = Path.Combine(tmp, "dl"); Directory.CreateDirectory(rel); Directory.CreateDirectory(dl); var big = new byte[3_000_000]; new Random(1).NextBytes(big); File.WriteAllBytes(Path.Combine(rel, "a.bin"), big); Sums(rel);
    using (var s = new Server { Dir = rel, Version = "1.4.0" }) {
      Ok(Update.Latest(s.Home) == new Version(1, 4, 0), "номер последней версии из перенаправления"); var v = new Version(1, 4, 0);
      Ok(File.ReadAllBytes(Update.Fetch(s.Home, v, "a.bin", dl)).AsSpan().SequenceEqual(big), "загрузка с проверкой суммы");
      big[5] ^= 1; File.WriteAllBytes(Path.Combine(rel, "a.bin"), big); Ok(Throws<InvalidDataException>(() => Update.Fetch(s.Home, v, "a.bin", dl)) && !File.Exists(Path.Combine(dl, "a.bin")), "подменённый файл отвергнут и удалён");
      Ok(Throws<InvalidDataException>(() => Update.Fetch(s.Home, v, "b.bin", dl)) && Throws<IOException>(() => Update.Fetch(s.Home, new(9, 9, 9), "a.bin", dl)), "нет файла или выпуска");
      s.Version = ""; bool none = false; try { none = Update.Latest(s.Home) is null; } catch (IOException) { none = true; } Ok(none, "выпусков ещё нет"); s.Dispose(); Ok(Throws<IOException>(() => Update.Latest(s.Home)), "нет связи"); }
    void Set(string d) { if (Directory.Exists(d)) Directory.Delete(d, true); Tree(Path.Combine(d, "app"), ("p.exe", "1"), ("lib/x.dll", "1"), ("portable.txt", "мой"), ("data/history.db", "история"), ("своё.txt", "мой")); Tree(Path.Combine(d, "app", "update", "new"), ("p.exe", "2"), ("lib/x.dll", "2"), ("lib/y.dll", "2"), ("new.dll", "2"), ("portable.txt", "чужой")); }
    string w = Path.Combine(tmp, "swap"), app = Path.Combine(w, "app"), from = Path.Combine(app, "update", "new"), old = Path.Combine(app, "update", "old"); Set(w); string was = Show(app);
    Update.Swap(from, app, old); Ok(Show(app) == "data/history.db=история lib/x.dll=2 lib/y.dll=2 new.dll=2 p.exe=2 portable.txt=мой своё.txt=мой", "файлы заменены, история и метка переносной версии целы: " + Show(app));
    Update.Back(from, app, old); Ok(Show(app).Replace(" new.dll=2", "") == was, "возврат прежней версии: " + Show(app));
    Set(w); using (var hold = new FileStream(Path.Combine(app, "p.exe"), FileMode.Open, FileAccess.Read, FileShare.Read)) Ok(Throws<IOException>(() => Update.Swap(from, app, old, 300)), "файл занят"); Ok(Show(app).Replace(" new.dll=2", "") == was, "после неудачи всё на месте: " + Show(app)); }

  /// Настоящие программы двух версий: переносная, сломанный выпуск, установщик. Буфер не читается, клавиши не занимаются.
  /// distNew = github: старая версия обновляется с настоящей страницы выпусков.
  public static int E2E(string distOld, string vOld, string distNew, string vNew) {
    int bad = 0; void Ok(bool c, string n) { if (!c) bad++; Console.WriteLine((c ? "ok   " : "FAIL ") + n); }
    bool Until(Func<bool> f, int ms) { long t = Environment.TickCount64 + ms; while (!f()) { if (Environment.TickCount64 > t) return false; Thread.Sleep(100); } return true; }
    string tmp = Path.Combine(Path.GetTempPath(), "fastclip-update-" + Environment.ProcessId); Directory.CreateDirectory(tmp); using var srv = new Server();
    void Prepare(string data) { using var s = new Store(data); s.Set("hotkey", "0,0"); s.Set("paused", "1"); s.Set("update.auto", "0"); var r = new RawClip { AppPath = @"C:\x\a.exe", Title = "Окно" }; r.Formats["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes("запись до обновления\0"); s.Add(Normalizer.Make(r)!); }
    string Get(string data, string key) { using var s = new Store(data, true); return s.Get(key); }
    string Ver(string dir) { try { return FileVersionInfo.GetVersionInfo(Path.Combine(dir, "FastClip.exe")).ProductVersion?.Split('+')[0] ?? ""; } catch (IOException) { return ""; } }
    int Pid(string data) { nint h = Ipc.Agent(data); if (h == 0) return 0; Win32.GetWindowThreadProcessId(h, out uint p); return (int)p; }
    void Go(string name, string app, string data, string expect, bool works) {
      Ok(Until(() => Pid(data) != 0, 10000), name + ": запущена " + Ver(app)); int pid = Pid(data); var sw = Stopwatch.StartNew();
      Ipc.SendSetting(data, "update", "check"); bool ready = Until(() => Get(data, "update.state") == "ready|" + srv.Version, 60000); Ok(ready, $"{name}: загружена и проверена за {sw.ElapsedMilliseconds} мс, {Get(data, "update.state")}");
      sw.Restart(); Ipc.SendSetting(data, "update", "apply"); bool again = Until(() => Pid(data) is var p && p != 0 && p != pid && (works || Get(data, "update.state").StartsWith("error")), 90000); Ok(again && Ver(app) == expect, $"{name}: снова работает через {sw.ElapsedMilliseconds} мс, версия {Ver(app)}, ждали {expect}");
      Thread.Sleep(1500); using (var s = new Store(data, true)) { Ok(s.Ids(default) is [var one] && s.ReadText(one) == "запись до обновления", name + ": история цела"); Ok(s.Get("update.from") == "" && s.Get("update.state").StartsWith("error") == !works && s.Get("update.broken") == (works ? "" : srv.Version), name + ": состояние «" + s.Get("update.state") + "»"); }
    }
    void Quit(string data) { nint a = Ipc.Agent(data); int pid = Pid(data); if (a == 0) return; Win32.PostMessageW(a, Ipc.Quit, 0, 0); Until(() => Process.GetProcesses().All(p => p.Id != pid), 15000); }
    Process Start(string exe, params string[] args) { var i = new ProcessStartInfo(exe) { UseShellExecute = false }; foreach (var a in args) i.ArgumentList.Add(a); return Process.Start(i)!; }
    string log = "";
    try {
      string app = Path.Combine(tmp, "p", "FastClip"), data = Path.Combine(app, "data"); ZipFile.ExtractToDirectory(Path.Combine(distOld, $"FastClip-{vOld}-portable.zip"), Path.Combine(tmp, "p")); Prepare(data);
      if (distNew == "github") { srv.Version = vNew = Update.Latest(Update.Home)!.ToString(); Start(Path.Combine(app, "FastClip.exe"), "--no-ui"); Go("с GitHub", app, data, vNew, true); Quit(data); log = File.ReadAllText(Path.Combine(data, "fastclip.log")); throw new OperationCanceledException(); }
      srv.Dir = distNew; srv.Version = vNew; Start(Path.Combine(app, "FastClip.exe"), "--no-ui", "--update-from", srv.Home); Go("переносная", app, data, vNew, true); Ok(File.Exists(Path.Combine(app, "portable.txt")), "переносная: осталась переносной"); Ok(Until(() => !Directory.Exists(Path.Combine(app, "update")), 40000), "переносная: за собой убрано");
      // выпуск, в котором программа не запускается, и выпуск, где она сразу закрывается с ошибкой
      foreach (var (name, exe) in new[] { ("битый exe", (string?)null), ("падает при запуске", Path.Combine(Environment.SystemDirectory, "where.exe")) }) {
        string b = Path.Combine(tmp, "bad"), z = Path.Combine(b, "x", "FastClip"); if (Directory.Exists(b)) Directory.Delete(b, true); ZipFile.ExtractToDirectory(Path.Combine(distNew, $"FastClip-{vNew}-portable.zip"), Path.Combine(b, "x")); if (exe is null) File.WriteAllText(Path.Combine(z, "FastClip.exe"), "не программа"); else File.Copy(exe, Path.Combine(z, "FastClip.exe"), true);
        srv.Dir = b; srv.Version = "9.0.0"; ZipFile.CreateFromDirectory(Path.Combine(b, "x"), Path.Combine(b, "FastClip-9.0.0-portable.zip")); Sums(b); Go(name, app, data, vNew, false); }
      Quit(data); log = File.ReadAllText(Path.Combine(data, "fastclip.log"));
      string inst = Path.Combine(tmp, "s"), sd = Path.Combine(tmp, "sd"); Prepare(sd); string? run = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "FastClip", null) as string;
      Start(Path.Combine(distOld, $"FastClip-{vOld}-setup.exe"), "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/TASKS=", "/DIR=" + inst).WaitForExit(); Ok(Ver(inst) == vOld, "установщик поставил " + Ver(inst));
      srv.Dir = distNew; srv.Version = vNew; Start(Path.Combine(inst, "FastClip.exe"), "--data", sd, "--no-ui", "--update-from", srv.Home); Go("установленная", inst, sd, vNew, true);
      Ok((Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Run", "FastClip", null) as string) == run, "автозапуск не тронут"); Quit(sd); log += "--- установленная\n" + File.ReadAllText(Path.Combine(sd, "fastclip.log"));
      Start(Path.Combine(inst, "unins000.exe"), "/VERYSILENT", "/SUPPRESSMSGBOXES").WaitForExit(); Ok(Until(() => !File.Exists(Path.Combine(inst, "FastClip.exe")), 20000), "удаление");
    } catch (OperationCanceledException) { } catch (Exception e) { bad++; Console.WriteLine("EXCEPTION " + e); }
    Console.WriteLine("журнал:\n" + log); Thread.Sleep(1000); try { Directory.Delete(tmp, true); } catch (Exception e) { Console.WriteLine("осталась папка: " + e.Message); } Console.WriteLine($"ошибок: {bad}"); return bad; }
}
