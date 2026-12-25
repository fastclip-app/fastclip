using System.Diagnostics; using System.Text; using FastClip;
Console.OutputEncoding = Encoding.UTF8;
int fails = 0, checks = 0;
void Ok(bool c, string name) { checks++; if (!c) { fails++; Console.WriteLine("  FAIL " + name); } }
void Group(string n, Action a) { var sw = Stopwatch.StartNew(); int f = fails; try { a(); } catch (Exception e) { fails++; Console.WriteLine("  EXCEPTION " + e); } Console.WriteLine($"{(fails == f ? "ok  " : "FAIL")} {n} ({sw.ElapsedMilliseconds} ms)"); }
string dir = Path.Combine(Path.GetTempPath(), "fastclip-test-" + Environment.ProcessId);
var rnd = new Random(7);
Pixels Img(int w, int h, bool alpha, int style) { var b = new byte[w * h * 4]; for (int i = 0; i < w * h; i++) { int x = i % w, y = i / w; b[i * 4] = (byte)(style == 0 ? rnd.Next(256) : style == 1 ? x + y : (x / 16 + y / 16) % 2 * 200); b[i * 4 + 1] = (byte)(style == 0 ? rnd.Next(256) : x * 2); b[i * 4 + 2] = (byte)(style == 0 ? rnd.Next(256) : y); b[i * 4 + 3] = alpha ? (byte)rnd.Next(1, 256) : (byte)255; } return new(w, h, b, alpha); }
byte[] U16(string s) => Encoding.Unicode.GetBytes(s + "\0");
RawClip Txt(string s, string app = @"C:\x\notepad.exe", string? html = null) { var r = new RawClip { AppPath = app, Title = "Окно" }; r.Formats["CF_UNICODETEXT"] = U16(s); if (html != null) r.Formats["HTML Format"] = Encoding.UTF8.GetBytes(html); return r; }

if (args is ["desktop", var fcExe, var deskDir, var deskShots]) return Desktop.Run(fcExe, deskDir, deskShots);
if (args is ["update", var uOld, var uOldV, var uNew, var uNewV]) return Updating.E2E(uOld, uOldV, uNew, uNewV);
if (args is ["station", var agentExe]) return Station.Launch(agentExe);
if (args is ["station-child", var sDir, var sLog]) return Station.Child(sDir, sLog);
if (args is ["bench-shot", var shotDir]) { Bench.Shot(shotDir); return 0; }
if (args is ["bench", ..]) { Bench.Run(args); return 0; }
if (args is ["demo", var demoDir]) {
    using var st = new Store(demoDir); st.Main.Exec("PRAGMA synchronous=OFF"); long now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(); int n = 3000;
    (string app, string title, string text)[] t = [ (@"C:\a\browser.exe", "Документация", "Чтобы собрать проект, выполните команду dotnet publish -c Release. Готовая папка появится в bin"), (@"C:\a\notepad.exe", "Блокнот", "Обычный текст из заметки"), (@"C:\a\browser.exe", "Страница", "https://example.com/articles/clipboard?page=2"), (@"C:\a\editor.exe", "Store.cs", "public long[] Ids(Filter f)\r\n{\r\n    using var s = Main.Prep(sql);\r\n    while (s.Step()) l.Add(s.Long(0));\r\n}"), (@"C:\a\writer.exe", "Документ", "Длинный абзац из документа: список показывает его начало, а целиком он открывается в просмотре под списком. Оформление сохраняется вместе с текстом"), (@"C:\a\browser.exe", "Справка", "https://example.org/help"), (@"C:\a\notepad.exe", "Блокнот", "Ещё одна заметка, скопированная раньше"), (@"C:\a\editor.exe", "Терминал", "clip") ];
    for (int i = 0; i < n; i++) { var r = new RawClip { Time = now - (long)(n - i) * (i > n - 40 ? 400_000L : 7_000_000L) };
      if (i % 5 == 1) { int w = 320 + i % 7 * 180, h = 240 + i % 5 * 130; var b = new byte[w * h * 4]; int hue = i * 37; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) { int k = (y * w + x) * 4; bool c = (x - w / 2) * (x - w / 2) + (y - h / 2) * (y - h / 2) < h * h / 9; b[k] = (byte)(c ? 240 : hue + x * 90 / w); b[k + 1] = (byte)(c ? 240 - i % 90 : 60 + y * 120 / h); b[k + 2] = (byte)(c ? 250 : hue / 3 + 40); b[k + 3] = 255; } r.AppPath = @"C:\a\ShareX.exe"; r.Title = "Снимок окна " + i; r.Formats["CF_DIB"] = Dib.Build(new(w, h, b, false), false); }
      else if (i % 23 == 2) { r.AppPath = @"C:\Windows\explorer.exe"; r.Title = "Загрузки"; r.Formats["CF_HDROP"] = [20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. Encoding.Unicode.GetBytes($"D:\\Документы\\файл {i}.docx\0D:\\Документы\\таблица.xlsx\0\0")]; }
      else { var x = t[i % t.Length]; r.AppPath = x.app; r.Title = x.title; r.Formats["CF_UNICODETEXT"] = U16(i > n - 9 ? x.text : x.text + " " + i); if (i % 6 == 0) r.Formats["HTML Format"] = Encoding.UTF8.GetBytes("<b>" + x.text + "</b>" + i); }
      long id = st.Add(Normalizer.Make(r)!).id; if (i == n - 4 || i == n - 12) st.SetPinned(id, true); }
    st.Set("hotkey.ok", "1"); Console.WriteLine("demo ready"); return 0; }
Group("кодек: туда и обратно", () => {
    foreach (var (w, h) in new[] { (1, 1), (3, 2), (5, 1), (1, 7), (16, 16), (17, 33), (640, 480), (1920, 1080), (4000, 2500) })
        foreach (bool a in new[] { false, true }) for (int st = 0; st < 3; st++) { var p = Img(w, h, a, st); var d = ImageCodec.Decode(ImageCodec.Encode(p)); Ok(d.Width == w && d.Height == h && d.Alpha == a && d.Bgra.AsSpan().SequenceEqual(p.Bgra), $"{w}x{h} a={a} st={st}"); }
    var e = ImageCodec.Encode(Img(300, 200, false, 1));
    for (int i = 0; i < 300; i++) { var c = (byte[])e.Clone(); c[rnd.Next(c.Length)] ^= (byte)rnd.Next(1, 256); if (i % 3 == 0) c = c[..rnd.Next(c.Length)]; try { ImageCodec.Decode(c); } catch (InvalidDataException) { } catch (OutOfMemoryException) { } catch (OverflowException) { } }
});
Group("DIB: туда и обратно, мусорная альфа, повтор масок", () => {
    var p = Img(33, 21, false, 1); var r = Dib.Parse(Dib.Build(p, false))!; Ok(!r.Alpha && r.Bgra.AsSpan().SequenceEqual(p.Bgra), "32");
    var q = Img(33, 21, true, 1); var v5 = Dib.Build(q, true); r = Dib.Parse(v5)!; Ok(r.Alpha && r.Bgra.AsSpan().SequenceEqual(q.Bgra), "v5 alpha");
    var twice = new byte[v5.Length + 12]; v5.AsSpan(0, 124).CopyTo(twice); v5.AsSpan(40, 12).CopyTo(twice.AsSpan(124)); v5.AsSpan(124).CopyTo(twice.AsSpan(136)); Ok(Dib.Parse(twice)!.Bgra.AsSpan().SequenceEqual(q.Bgra), "masks twice");
    var junk = Dib.Build(p, false); for (int i = 43; i < junk.Length; i += 4) junk[i] = 1; r = Dib.Parse(junk)!; Ok(!r.Alpha && r.Bgra[3] == 255, "junk alpha");
    for (int i = 0; i < 3000; i++) { var c = (byte[])v5.Clone(); for (int k = 0; k < 3; k++) c[rnd.Next(60)] = (byte)rnd.Next(256); if (i % 2 == 0) c = c[..rnd.Next(c.Length)]; try { Dib.Parse(c); } catch (Exception e) when (e is OutOfMemoryException or OverflowException) { } }
});
Group("WIC: PNG и JPEG", () => { var p = Img(200, 100, true, 1); var d = Wic.Decode(Wic.Encode(p, false))!; Ok(d.Bgra.AsSpan().SequenceEqual(p.Bgra), "png"); Ok(Wic.Decode(Wic.Encode(Img(200, 100, false, 1), true))!.Width == 200, "jpeg"); Ok(Wic.Decode([1, 2, 3]) is null, "bad"); });
Group("разбор форматов", () => {
    Ok(Normalizer.Make(Txt("https://ya.ru/путь?q=1"))!.Kind == ClipKind.Link, "link"); Ok(Normalizer.Make(Txt("  \r\n ")) is null, "blank");
    var h = "Version:0.9\r\nStartHTML:0000000105\r\nEndHTML:0000000200\r\nStartFragment:0000000141\r\nEndFragment:0000000164\r\nSourceURL:https://a.b/c\r\n<html><body><!--StartFragment--><b>жир</b><!--EndFragment--></body></html>";
    var c = Normalizer.Make(Txt("жир", html: h))!; Ok(c.Url == "https://a.b/c" && c.Flags.HasFlag(ClipFlags.Html), "source url");
    var only = new RawClip(); only.Formats["HTML Format"] = Encoding.UTF8.GetBytes("<p>раз &amp; два</p><p>три</p>"); Ok(Normalizer.Make(only)!.SearchText.StartsWith("раз & два\nтри"), "html only");
    var df = new RawClip(); df.Formats["CF_HDROP"] = [20, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, .. Encoding.Unicode.GetBytes("C:\\а\\б.txt\0D:\\в.png\0\0")]; c = Normalizer.Make(df)!; Ok(c.Kind == ClipKind.Files && c.Size == 2 && c.Preview == "б.txt, в.png", "files");
    var jp = Img(300, 200, false, 1); var jb = Wic.Encode(jp, true); var ji = new RawClip(); ji.Formats["JFIF"] = jb; ji.Formats["CF_DIB"] = Dib.Build(Wic.Decode(jb)!, false); c = Normalizer.Make(ji)!; Ok(c.Parts.Exists(p => p.part == Part.Jpeg) && c.Pixels is null, "jpeg original kept");
    ji.Formats["CF_DIB"] = Dib.Build(Img(300, 200, false, 2), false); c = Normalizer.Make(ji)!; Ok(c.Pixels is not null && !c.Parts.Exists(p => p.part == Part.Jpeg), "foreign jpeg dropped");
});
Group("хранилище", () => {
    long a, b, img, big; string article = string.Concat(Enumerable.Range(0, 20000).Select(i => $"Абзац {i} про переключатель. ")); var pic = Img(800, 600, false, 1);
    using (var s = new Store(dir)) {
        a = s.Add(Normalizer.Make(Txt("Привет, Clipboard"))!).id; b = s.Add(Normalizer.Make(Txt("второй текст", @"C:\x\chrome.exe"))!).id;
        big = s.Add(Normalizer.Make(Txt(article))!).id; var ir = new RawClip { Title = "Скриншот панели" }; ir.Formats["CF_DIB"] = Dib.Build(pic, false); img = s.Add(Normalizer.Make(ir)!).id;
        Ok(a > 0 && b == a + 1, "ids"); var (a2, isNew, _) = s.Add(Normalizer.Make(Txt("Привет, Clipboard", html: "<b>Привет, Clipboard</b>"))!); Ok(!isNew && a2 > img && s.Row(a) is null && s.Row(a2)!.Copies == 2, "raise"); Ok(s.Read(a2, Part.Html) is not null, "html added"); a = a2;
        Ok(s.Add(Normalizer.Make(Txt("ещё новее"))!).id == a2 + 1, "sequence"); }
    using (var s = new Store(dir)) using (var ro = new Store(dir, true)) {
        Ok(ro.ReadText(a) == "Привет, Clipboard" && ro.ReadText(big) == article, "text"); Ok(ro.ReadImage(img)!.Bgra.AsSpan().SequenceEqual(pic.Bgra), "image"); Ok(ro.Thumb(ro.Row(img)!.ImageBlob) is { Length: > 100 }, "thumb");
        long[] F(string q, Filter f = default) { var l = new List<long>(); ro.Search(q, ro.Ids(f), l.AddRange, default); return [.. l]; }
        Ok(F("ПРИВЕТ")[0] == a, "case"); Ok(F("board clip").Length == 1, "substring words"); Ok(F("19999 про").Single() == big, "deep in article"); Ok(F("пр").Length >= 2, "2 chars"); Ok(F("панели").Single() == img, "image title"); Ok(F("\"").Length == 0 && F("a\"b OR c").Length == 0, "quotes"); Ok(F("привет", new(Kind: ClipKind.Image)).Length == 0, "scope");
        s.Many([a, b, img], Ipc.Pin); Ok(ro.Ids(new(Pinned: true)).Length == 3, "pin many"); s.Many([a, b, img], Ipc.Unpin); s.Many([a, b], Ipc.Delete); Ok(!ro.Ids(default).Intersect([a, b]).Any() && ro.Ids(new(Deleted: true)).Length == 2, "delete many"); s.Many([a, b], Ipc.Undelete); Ok(ro.Ids(default).Intersect([a, b]).Count() == 2 && ro.Ids(new(Pinned: true)).Length == 0, "undelete many");
        var byTime = ro.Ids(default); Ok(ro.IndexAt(byTime, long.MaxValue) == byTime.Length - 1 && ro.IndexAt(byTime, 0) == 0, "index at time");
        s.SetPinned(b, true); Ok(ro.Ids(new(Pinned: true)).Single() == b, "pin"); s.SetDeleted(big, true); Ok(!ro.Ids(default).Contains(big) && F("19999 про").Length == 0, "soft delete"); s.SetDeleted(big, false); Ok(F("19999 про").Length == 1, "undelete");
        s.SetDeleted(big, true); s.SetDeleted(img, true); Ok(s.Purge(long.MaxValue) == 2 && s.Main.Long("SELECT count(*) FROM dead_blobs") == 0, "purge"); Ok(s.Apps().Sum(x => x.Count) == ro.Ids(default).Length, "app counts"); s.BackupIfDue(); Ok(File.Exists(Path.Combine(dir, "backup", "history-1.db")), "backup");
        bool blocked = false; try { ro.Set("x", "y"); } catch (DbException) { blocked = true; } Ok(blocked, "reader cannot write"); }
});
Group("снимок экрана: сначала черновик, потом плотное сжатие", () => {
    string d3 = dir + "-draft"; var dibPic = Img(1600, 900, false, 1); var pngPic = Img(1500, 800, true, 1); byte[] png = Wic.Encode(pngPic, false);
    using (var s = new Store(d3)) using (var ro = new Store(d3, true)) {
        var r1 = new RawClip(); r1.Formats["CF_DIB"] = Dib.Build(dibPic, false);
        var r2 = new RawClip(); r2.Formats["PNG"] = png; r2.Formats["CF_DIB"] = Dib.Build(dibPic, false); r2.Formats["HTML Format"] = Encoding.UTF8.GetBytes("<img src=\"a.png\"/>"); // так кладёт ShareX
        long x = s.Add(Normalizer.Make(r1)!, quick: true).id, y = s.Add(Normalizer.Make(r2)!, quick: true).id, small = s.Add(Normalizer.Make(new RawClip { Formats = { ["CF_DIB"] = Dib.Build(Img(200, 100, false, 1), false) } })!, quick: true).id;
        Ok(ro.Row(y)!.Kind == ClipKind.Image && ro.Read(y, Part.Png)!.AsSpan().SequenceEqual(png), "PNG лёг как есть"); Ok(ro.Drafts().Count == 2, "мелкая картинка сжата сразу");
        Ok(ro.ReadImage(x)!.Bgra.AsSpan().SequenceEqual(dibPic.Bgra) && ro.ReadImage(y)!.Bgra.AsSpan().SequenceEqual(pngPic.Bgra), "черновик точка в точку");
        long old = ro.Row(x)!.ImageBlob, was = ro.Read(x, Part.Image)!.Length; foreach (long d in ro.Drafts()) s.FinishDraft(d, ro.Squeeze(d));
        Ok(ro.Drafts().Count == 0 && ro.Read(x, Part.Image)!.Length < was, "стало меньше"); Ok(ro.Thumb(old) is not null && ro.Thumb(ro.Row(x)!.ImageBlob) is not null, "миниатюра на месте по старому и новому номеру");
        Ok(s.FinishDeletes() > 0 && ro.Thumb(old) is null && ro.ReadImage(x)!.Bgra.AsSpan().SequenceEqual(dibPic.Bgra) && ro.ReadImage(y)!.Bgra.AsSpan().SequenceEqual(pngPic.Bgra), "после уборки точка в точку");
        var again = new RawClip(); again.Formats["CF_DIB"] = Dib.Build(dibPic, false); var (_, isNew, _) = s.Add(Normalizer.Make(again)!, quick: true); Ok(!isNew && ro.Drafts().Count == 0, "повтор снимка не создаёт черновик");
        var gone = new RawClip(); gone.Formats["CF_DIB"] = Dib.Build(Img(1600, 900, false, 2), false); long z = s.Add(Normalizer.Make(gone)!, quick: true).id; s.SetDeleted(z, true); s.Purge(long.MaxValue); foreach (long d in ro.Drafts()) s.FinishDraft(d, ro.Squeeze(d)); Ok(ro.Drafts().Count == 0 && ro.Row(z) is null, "черновик удалённой записи забыт"); }
    Directory.Delete(d3, true);
});
Group("картинка из версии 1.0.0 узнаётся по старому хэшу", () => {
    string d4 = dir + "-old"; var p = Img(1501, 701, false, 1); RawClip R(Pixels x) { var r = new RawClip(); r.Formats["CF_DIB"] = Dib.Build(x, false); return r; } long id;
    using (var s = new Store(d4)) { id = s.Add(Normalizer.Make(R(p))!).id; using (var u = s.Main.Prep("UPDATE clips SET hash=?2 WHERE id=?1")) u.Bind(1, id).Bind(2, Normalizer.OldImageHash(p)).Done(); s.Main.Run("DELETE FROM settings WHERE key='oldhash'"); }
    using (var s = new Store(d4)) {
        var q = new Pixels(p.Width, p.Height, (byte[])p.Bgra.Clone(), false); q.Bgra[^4] ^= 1; var (other, isNew, _) = s.Add(Normalizer.Make(R(q))!, quick: true); Ok(isNew && s.Row(id)!.Color == s.Row(other)!.Color, "похожая картинка — новая запись");
        var (again, fresh, old) = s.Add(Normalizer.Make(R(p))!, quick: true); Ok(!fresh && old == id && s.Row(again)!.Copies == 2, "та же картинка поднялась"); Ok(!s.Add(Normalizer.Make(R(p))!).isNew && !s.Add(Normalizer.Make(R(q))!).isNew && s.Ids(default).Length == 2, "дальше узнаётся по новому хэшу"); }
    using (var s = new Store(d4)) Ok(s.Get("oldhash") == id.ToString(), "граница старых записей не сдвигается");
    foreach (int n in new[] { 1, 3, 8, 9, 31, 64 }) { var b = new byte[n * 4]; Ok(Dib.AlphaRange(b) == (true, false), "альфа 0"); Array.Fill(b, (byte)255); Ok(Dib.AlphaRange(b) == (false, true), "альфа 255"); b[^1] = 7; Ok(Dib.AlphaRange(b) == (false, false), "альфа в последней точке"); }
    Directory.Delete(d4, true);
});
Group("обновление: загрузка, замена файлов, откат", () => { string d5 = dir + "-update"; Directory.CreateDirectory(d5); Updating.Run(d5, Ok); Directory.Delete(d5, true); });
Group("дни для календаря", () => {
    string d6 = dir + "-days"; using (var s = new Store(d6)) {
        var at = new DateTime(2026, 3, 1, 23, 59, 0); var ids = new List<long>(); long Put(DateTime t) { var r = Txt("день " + t.ToString("O") + rnd.Next()); r.Time = new DateTimeOffset(t).ToUnixTimeMilliseconds(); long id = s.Add(Normalizer.Make(r)!).id; ids.Add(id); return id; }
        Put(at); Put(at.AddSeconds(59)); Put(at.AddMinutes(1)); Put(at.AddDays(40)); Put(at.AddYears(1)); var d = s.Days([.. ids]);
        Ok(d.Count == 4 && d[new(2026, 3, 1)] == 2 && d[new(2026, 3, 2)] == 1 && d[new(2026, 4, 10)] == 1 && d[new(2027, 3, 1)] == 1, "записи по дням, граница в полночь"); Ok(s.Days([ids[1], ids[3]]) is { Count: 2 } two && two[new(2026, 3, 1)] == 1, "только из найденных"); Ok(s.Days([]).Count == 0, "пусто"); }
    Directory.Delete(d6, true);
});
Group("проверка и копия базы во время записи", () => {
    string d2 = dir + "-stress"; int bad = 0, runs = 0; string first = ""; bool stop = false;
    using (var s = new Store(d2)) {
        var th = new Thread(() => { while (!stop) { using var db = new Db(Path.Combine(d2, "history.db")); using var q = db.Prep("PRAGMA quick_check(1)"); q.Step(); runs++; if (q.Text(0) != "ok") { bad++; if (first == "") first = q.Text(0); } } }); th.Start();
        for (int i = 0; i < 1500; i++) s.Add(Normalizer.Make(Txt($"запись номер {i} {rnd.Next()}"))!); stop = true; th.Join();
        using var db2 = new Db(Path.Combine(d2, "history.db")); using var q2 = db2.Prep("PRAGMA quick_check(1)"); q2.Step(); Ok(q2.Text(0) == "ok", "после записи: " + q2.Text(0)); }
    Console.WriteLine($"  проверок {runs}, не ok: {bad} {first}"); Ok(bad == 0, "quick_check"); Directory.Delete(d2, true);
});
try { Directory.Delete(dir, true); } catch (IOException e) { Console.WriteLine("temp left: " + e.Message); }
Console.WriteLine($"checks {checks}, failed {fails}");
return fails;
