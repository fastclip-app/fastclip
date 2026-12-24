using System.Diagnostics; using System.Text; using FastClip;
static class Bench {
  /// Путь снимка по этапам, медиана в мс: bench-shot <пустая папка на нужном диске>
  public static void Shot(string dir) {
    double Med(Action f, int n = 9) { var l = new List<double>(); for (int i = 0; i < n + 3; i++) { var sw = Stopwatch.StartNew(); f(); if (i > 2) l.Add(sw.Elapsed.TotalMilliseconds); } l.Sort(); return l[n / 2]; }
    var rnd = new Random(1);
    Pixels Make(int w, int h, bool photo) { var b = new byte[w * h * 4]; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int i = (y * w + x) * 4; bool ink = y % 22 is > 4 and < 17 && x % 9 < 7 && ((x / 9 * 7919 ^ y / 22 * 104729 ^ x % 9 * (y % 22) * 31) & 3) == 0; int v = photo ? (int)(90 + 60 * Math.Sin(x / 170.0) + 50 * Math.Cos(y / 130.0)) + rnd.Next(9) : ink ? 40 + x % 3 * 50 : x < 300 ? 235 : 250; b[i] = (byte)v; b[i + 1] = (byte)(photo ? v + 9 : v); b[i + 2] = (byte)(photo ? v / 2 + 40 : v); b[i + 3] = 255; } return new(w, h, b, false); }
    using var s = new Store(dir); int mark = 0;
    foreach (var (name, w, h, photo) in new[] { ("1080p экран", 1920, 1080, false), ("4K экран", 3840, 2160, false), ("4K фото", 3840, 2160, true) }) {
      var p = Make(w, h, photo); byte[] png = Wic.Encode(p, false), dib = Dib.Build(p, false), fci = ImageCodec.Encode(p, true); var small = ImageCodec.Downscale(p, 320, 200);
      Console.WriteLine($"{name}: PNG {png.Length >> 10} КБ, черновик {fci.Length >> 10} КБ | PNG в точки {Med(() => Wic.Decode(png)):F0} | DIB в точки {Med(() => Dib.Parse(dib)):F0} | SHA-256 точек {Med(() => System.Security.Cryptography.SHA256.HashData(p.Bgra)):F0} | быстрое сжатие {Med(() => ImageCodec.Encode(p, true)):F0} | проверка {Med(() => ImageCodec.Decode(fci).Bgra.AsSpan().SequenceEqual(p.Bgra)):F0} | уменьшение {Med(() => ImageCodec.Downscale(p, 320, 200)):F0} | миниатюра JPEG {Med(() => Wic.Encode(small, true)):F0}");
      foreach (bool asPng in new[] { true, false }) { var make = new List<double>(); var prep = new List<double>(); var add = new List<double>();
        for (int i = 0; i < 12; i++) { p.Bgra[0] = (byte)++mark; p.Bgra[4] = (byte)(mark >> 8); var r = new RawClip(); r.Formats[asPng ? "PNG" : "CF_DIB"] = asPng ? Wic.Encode(p, false) : Dib.Build(p, false);
          var sw = Stopwatch.StartNew(); var c = Normalizer.Make(r)!; double t1 = sw.Elapsed.TotalMilliseconds; Store.Prepare(c, true); double t2 = sw.Elapsed.TotalMilliseconds; s.Add(c, true); double t3 = sw.Elapsed.TotalMilliseconds; if (i > 2) { make.Add(t1); prep.Add(t2 - t1); add.Add(t3 - t2); } }
        make.Sort(); prep.Sort(); add.Sort(); Console.WriteLine($"  {(asPng ? "из PNG" : "из DIB")}: разбор {make[4]:F0} + подготовка {prep[4]:F0} + запись на диск {add[4]:F0} (худшая {add[^1]:F0})"); } }
  }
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
