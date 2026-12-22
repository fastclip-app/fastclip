using System.Diagnostics; using System.Text; using FastClip;
static class Bench {
  public static void Run(string[] a) {
    string dir = a[1]; int n = int.Parse(a[2]); var rnd = new Random(1);
    string[] w = "буфер обмена история запись текст ссылка картинка проект договор аренда сборка ошибка window clipboard search native request server update release version файл папка сообщение заметка видео музыка перевод строка панель список настройка поиск быстрый хранение".Split(' ');
    var sw = Stopwatch.StartNew();
    using (var s = new Store(dir)) { s.Main.Exec("PRAGMA synchronous=OFF"); // только для наполнения тестовой базы
      long have = s.Ids(default).Length;
      for (long i = have; i < n; i++) { var sb = new StringBuilder(); int k = rnd.Next(4, 60); for (int j = 0; j < k; j++) sb.Append(w[rnd.Next(w.Length)]).Append(rnd.Next(8) == 0 ? rnd.Next(100000).ToString() : "").Append(' '); sb.Append(i); if (i == 1234) sb.Append(" иголкавстоге");
        var r = new RawClip { AppPath = $@"C:\app\{rnd.Next(40)}.exe", Title = "Окно", Time = 1700000000000 + i * 60000 }; r.Formats["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes(sb.ToString()); s.Add(Normalizer.Make(r)!);
        if (i % 100000 == 99999) Console.WriteLine($"  {i + 1} rows, {sw.Elapsed.TotalSeconds:F0} s"); }
      s.Main.Exec("PRAGMA synchronous=FULL"); s.Main.Exec("PRAGMA wal_checkpoint(TRUNCATE)");
      Console.WriteLine($"fill {sw.Elapsed.TotalSeconds:F0} s; files MB: " + string.Join(", ", new DirectoryInfo(dir).GetFiles().Select(f => $"{f.Name} {f.Length / 1e6:F0}")));
      var lat = new List<double>(); for (int i = 0; i < 200; i++) { var r = new RawClip(); r.Formats["CF_UNICODETEXT"] = Encoding.Unicode.GetBytes("новая запись " + rnd.Next() + rnd.Next()); sw.Restart(); s.Add(Normalizer.Make(r)!); lat.Add(sw.Elapsed.TotalMilliseconds); } lat.Sort(); Console.WriteLine($"add one clip, full fsync: p50 {lat[100]:F1} ms, p95 {lat[190]:F1} ms, max {lat[^1]:F1} ms"); }
    sw.Restart(); using var ro = new Store(dir, true); Console.WriteLine($"open {sw.Elapsed.TotalMilliseconds:F1} ms");
    void T(string name, Func<object> f) { sw.Restart(); var x = f(); Console.WriteLine($"{name}: {sw.Elapsed.TotalMilliseconds:F1} ms -> {x}"); }
    long[] ids = []; T("all ids", () => (ids = ro.Ids(default)).Length); T("ids by kind", () => ro.Ids(new(Kind: ClipKind.Text)).Length); T("ids by app", () => ro.Ids(new(App: 3)).Length); T("apps with counts", () => ro.Apps().Count);
    T("first page, 24 rows", () => ids[^24..].Select(i => ro.Row(i)).Count(r => r != null)); T("random 1000 rows", () => Enumerable.Range(0, 1000).Count(_ => ro.Row(ids[rnd.Next(ids.Length)]) != null));
    foreach (var q in new[] { "иголкавстоге", "договор аренда", "clip", "настройка", "жъщ", "ab", "xq", "99999" }) { double first = -1; int c = 0; sw.Restart(); ro.Search(q, ids, b => { if (first < 0) first = sw.Elapsed.TotalMilliseconds; c += b.Count; }, default); Console.WriteLine($"search '{q}': first {first:F1} ms, all {sw.Elapsed.TotalMilliseconds:F0} ms, found {c}"); }
    Console.WriteLine($"private MB {Process.GetCurrentProcess().PrivateMemorySize64 / 1048576}");
  } }
