using System.Diagnostics; using System.Runtime.InteropServices; using FastClip;
/// Длинный снимок без экрана: нарисованная страница, окно поверх неё и любые движения. Итог сверяется со страницей точка в точку.
static class Scroll {
  sealed class Page {
    public readonly int W, H; public readonly uint[] Px;
    public Page(int w, int h, int seed, bool table = false) {
      W = w; H = h; Px = new uint[w * h]; Array.Fill(Px, 0xFFFFFFFFu); var r = new Random(seed); var gr = new Random(5);
      var glyphs = Enumerable.Range(0, 40).Select(_ => { var g = new bool[70]; for (int s = 0; s < 3; s++) { int x = gr.Next(6), y = gr.Next(9); bool v = gr.Next(2) == 0; for (int k = 0; k < 6; k++) { int xx = v ? x : k, yy = v ? Math.Min(9, y + k) : y; g[yy * 7 + xx] = true; } } return g; }).ToArray(); // буквы одни и те же, как в настоящем тексте
      for (int y = 6; y + 12 < h; y += 20) { if (r.Next(9) == 0) continue; int x = 10; while (x < w - 60) { int len = r.Next(2, 9); if (r.Next(12) == 0) { x += r.Next(40, 120); continue; } for (int c = 0; c < len; c++, x += 8) { var g = glyphs[r.Next(40)]; for (int i = 0; i < 70; i++) if (g[i] && x + i % 7 < w) Px[(y + i / 7) * w + x + i % 7] = 0xFF202020; } x += 6; } }
      if (table) { for (int x = 0; x < w; x += 90) for (int y = 0; y < h; y++) Px[y * w + x] = 0xFFC8C8C8; for (int y = 0; y < h; y += 20) for (int x = 0; x < w; x++) Px[y * w + x] = 0xFFC8C8C8; }
      else for (int n = 0; n < w * h / 700_000; n++) { int pw = Math.Min(260, w / 2), ph = 140, px = r.Next(w - pw), py = r.Next(h - ph); for (int y = 0; y < ph; y++) for (int x = 0; x < pw; x++) Px[(py + y) * w + px + x] = 0xFF000000 | (uint)(x * 200 / pw + r.Next(9) << 16 | y + r.Next(9) << 8 | (x + y) / 3); }
    } }
  static uint[] Shot(Page p, int x, int y, int w, int h, Action<uint[]>? over = null) { var f = new uint[w * h]; for (int r = 0; r < h; r++) p.Px.AsSpan((y + r) * p.W + x, w).CopyTo(f.AsSpan(r * w)); over?.Invoke(f); return f; }
  static void Box(uint[] f, int w, int x, int y, int bw, int bh, uint c, int seed = 0) { var r = new Random(seed); for (int j = 0; j < bh; j++) for (int i = 0; i < bw; i++) f[(y + j) * w + x + i] = seed != 0 && i % 9 > 2 && j % 14 > 4 && (i / 9 * 31 + j / 14 * 17 + seed) % 5 < 3 && (i ^ j) % 3 != 0 ? 0xFF000000 | c ^ 0x00B0B0B0 : c; }
  static uint At(Pixels p, int x, int y) => x >= p.Width || y >= p.Height ? 0 : MemoryMarshal.Cast<byte, uint>(p.Bgra)[y * p.Width + x];
  static long Diff(Pixels o, int ox, int oy, Page p, int px, int py, int w, int h) { long n = 0; int l = w, t = h, r = 0, b = 0; if (ox + w > o.Width || oy + h > o.Height) return -1; for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (At(o, ox + x, oy + y) != p.Px[(py + y) * p.W + px + x]) { n++; l = Math.Min(l, x); t = Math.Min(t, y); r = Math.Max(r, x); b = Math.Max(b, y); } if (n > 0) Console.WriteLine($"       отличия {n}: {l},{t} – {r},{b}, область {w}×{h}"); return n; }

  public static void Run(Action<bool, string> Ok) {
    var page = new Page(900, 6000, 1); const int W = 900, H = 700;
    { var s = new Stitcher(W, H); int y = 0; foreach (int d in new[] { 0, 3, 40, 120, 333, 500, 250, 90, 600, 17, 400 }) { y += d; s.Add(Shot(page, 0, y, W, H)); } var o = s.Finish(); Ok(o.Width == W && o.Height == y + H && Diff(o, 0, 0, page, 0, 0, W, y + H) == 0, "вниз, без ничего поверх"); }
    { var s = new Stitcher(W, H); int y = 5200; foreach (int d in new[] { 0, 30, 400, 77, 510, 300 }) { y -= d; s.Add(Shot(page, 0, y, W, H)); } var o = s.Finish(); Ok(o.Height == 5200 - y + H && Diff(o, 0, 0, page, 0, y, W, o.Height) == 0, "вверх"); }

    // сайт: шапка 64, панель 200, низ 40, плавающая кнопка, полоса прокрутки
    foreach (bool up in new[] { false, true }) {
      const int T = 64, L = 200, B = 40, R = 15, w = 1200, h = 800; var pg = new Page(w - L - R, 5000, 2); int cw = w - L - R, ch = h - T - B, top = up ? 3000 : 0, y = top;
      uint[] Site(int at) { var f = new uint[w * h]; Array.Fill(f, 0xFFFFFFFFu); for (int r = 0; r < ch; r++) pg.Px.AsSpan((at + r) * pg.W, cw).CopyTo(f.AsSpan((T + r) * w + L)); Box(f, w, 0, 0, w, T, 0xFF3050A0, 3); Box(f, w, 0, T, L, h - T, 0xFFE8E8F0, 4); Box(f, w, L, h - B, w - L, B, 0xFF303030, 6); Box(f, w, w - 100, h - 120, 56, 56, 0xFF20A060, 7); Box(f, w, w - R, T, R, ch, 0xFFF0F0F0); Box(f, w, w - R + 3, T + at * (ch - 90) / 5000, R - 6, 90, 0xFF909090); return f; }
      var s = new Stitcher(w, h); foreach (int d in new[] { 0, 53, 210, 380, 400, 120, 333, 410 }) { y += up ? -d : d; s.Add(Site(y)); }
      var o = s.Finish(); int span = Math.Abs(y - top) + ch, from = Math.Min(y, top); string n = up ? "сайт вверх" : "сайт вниз";
      Ok(o.Height == span + T + B, n + ": высота " + o.Height + " из " + (span + T + B)); Ok(o.Width == w - R, n + ": полосы прокрутки нет, ширина " + o.Width);
      long bad = Diff(o, L, T, pg, 0, from, cw - 101, span); Ok(bad == 0, n + ": содержимое без шапки и панели внутри, лишних точек " + bad);
      long btn = Diff(o, L + cw - 101, T, pg, cw - 101, from, 100, span); Ok(btn is > 0 and <= 56 * 56, n + ": кнопка один раз, точек " + btn);
      var first = Site(up ? y : top); bool head = true, side = true; for (int r = 0; r < T; r++) for (int x = 0; x < w - R; x++) head &= At(o, x, r) == first[r * w + x]; for (int r = T; r < h - B; r++) for (int x = 0; x < L; x++) { bool e = At(o, x, r) == first[r * w + x]; if (side && !e) Console.WriteLine($"       панель с точки {x},{r}"); side &= e; } Ok(head, n + ": шапка сверху"); Ok(side, n + ": панель один раз, у верхнего края");
      bool tail = true; for (int r = h - B; r < h; r++) for (int x = L; x < w - R; x++) tail &= At(o, x, o.Height - h + r) == first[r * w + x]; Ok(tail, n + ": низ снизу"); }

    // окошко браузера поверх шапки, панели и содержимого, мелкие шаги, полоса прокрутки поперёк движения
    foreach (bool side in new[] { false, true }) {
      const int T = 60, L = 190, R = 15, w = 1200, h = 800, pw = 320, ph = 180; var pg = new Page(3000, 3000, 31); int cw = w - L - R, ch = h - T - R, at = 0;
      uint[] Site(int s) { var f = new uint[w * h]; int x = side ? s : 0, y = side ? 0 : s; for (int r = 0; r < ch; r++) pg.Px.AsSpan((y + r) * pg.W + x, cw).CopyTo(f.AsSpan((T + r) * w + L)); Box(f, w, 0, 0, w, T, 0xFF3050A0, 3); Box(f, w, 0, T, L, h - T, 0xFFE8E8F0, 4);
        Box(f, w, 0, h - R, w, R, 0xFF2C2C2C); Box(f, w, 20 + x / 4, h - R + 3, 400, R - 6, 0xFF9F9F9F); Box(f, w, w - R, 0, R, h, 0xFF2C2C2C); Box(f, w, w - R + 3, 20 + y / 4, R - 6, 200, 0xFF9F9F9F);
        Box(f, w, 4, 28, pw, ph, 0xFF202020); Box(f, w, 20, 40, 200, 30, 0xFF202020, 5); Box(f, w, 20, 100, 288, 1, 0xFF909090); Box(f, w, 20, 131, 288, 1, 0xFF909090); Box(f, w, 150, 160, 150, 30, 0xFFA0C0FF, 9); Box(f, w, w - 100, h - 120, 56, 56, 0xFF20A060, 7); return f; }
      var s = new Stitcher(w, h); foreach (int d in new[] { 0, 22, 70, 23, 44, 36, 47, 36, 21, 35, 57, 80, 30, 56, 40, 41, 120, 200, 18, 15 }) { at += d; s.Add(Site(at)); }
      var o = s.Finish(); string n = side ? "окошко, вбок" : "окошко, вниз"; var first = Site(0);
      Ok(o.Width == w - R + (side ? at : 0) && o.Height == h - R + (side ? 0 : at), $"{n}: полос прокрутки нет, {o.Width}×{o.Height}");
      int bad = 0; for (int r = 0; r < 28 + ph; r++) for (int x = 0; x < 4 + pw; x++) if (At(o, x, r) != first[r * w + x]) bad++; Ok(bad == 0, n + ": окошко целое, лишних точек " + bad);
      long rest = side ? Diff(o, 4 + pw, T, pg, 4 + pw - L, 0, at + cw - 101 - (4 + pw - L), ch) : Diff(o, L, 28 + ph, pg, 0, 28 + ph - T, cw - 101, at + h - R - 28 - ph); Ok(rest == 0, n + ": дальше чисто, лишних точек " + rest);
      if (side) { bad = 0; for (int r = 0; r < T; r++) for (int x = w - R; x < o.Width - 40; x++) if (At(o, x, r) != 0xFF3050A0 && bad++ == 0) Console.WriteLine($"       шапка с точки {x},{r} из {o.Width}"); Ok(bad == 0, n + ": шапка тянется своим фоном, лишних точек " + bad); }
      long btn = side ? Diff(o, L + at + cw - 101, T, pg, at + cw - 101, 0, 101, ch) : Diff(o, L + cw - 101, T, pg, cw - 101, 0, 101, at + ch); Ok(btn is > 0 and <= 56 * 56, n + ": кнопка одна, точек " + btn); }

    // карта: любые направления, по диагонали, с возвратами
    { var map = new Page(4000, 4000, 9); const int w = 700, h = 500; var s = new Stitcher(w, h); var r = new Random(4); int x = 1500, y = 1500, x0 = x, y0 = y, x1 = x, y1 = y; var seen = new List<(int, int)>(); bool lost = false;
      for (int i = 0; i < 70; i++) { lost |= s.Add(Shot(map, x, y, w, h)) == Stitcher.Step.Lost; seen.Add((x, y)); x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y); x = Math.Clamp(x + r.Next(-300, 330), 0, 3300); y = Math.Clamp(y + r.Next(-220, 200), 0, 3500); }
      var o = s.Finish(); long bad = 0; foreach (var (a, b) in seen) bad += Diff(o, a - x0, b - y0, map, a, b, w, h); Console.WriteLine($"     ожидалось {x1 - x0 + w}×{y1 - y0 + h}, терялся {lost}"); Ok(!lost && o.Width == x1 - x0 + w && o.Height == y1 - y0 + h && bad == 0, $"во все стороны и по диагонали: {o.Width}×{o.Height}, лишних точек {bad}"); }

    // таблица с закреплёнными строкой и столбцом: сначала вниз, потом вправо
    { const int T = 24, L = 60, w = 900, h = 600; var t = new Page(3000, 3000, 11, true); var cols = new Page(3000, T, 12); var rows = new Page(200, 3000, 13);
      uint[] Sheet(int x, int y) { var f = new uint[w * h]; for (int j = 0; j < h; j++) for (int i = 0; i < w; i++) f[j * w + i] = j < T && i < L ? 0xFFD0D0D0 : j < T ? cols.Px[j * 3000 + x + i - L] ^ 0x101010 : i < L ? rows.Px[(y + j - T) * 200 + i] ^ 0x101010 : t.Px[(y + j - T) * 3000 + x + i - L]; return f; }
      for (int order = 0; order < 2; order++) { var s = new Stitcher(w, h); int x = 0, y = 0; for (int i = 0; i < 12; i++) { s.Add(Sheet(x, y)); if (i < 6 == (order == 0)) y += 230; else x += 310; } s.Add(Sheet(x, y)); for (int i = 0; i < 6; i++) { if (order == 0) y -= 230; else x -= 310; s.Add(Sheet(x, y)); }
        var o = s.Finish(); string n = order == 0 ? "таблица вниз и вправо" : "таблица вправо и вниз"; int gw = 6 * 310 + w, gh = 6 * 230 + h; bool head = true, side = true; for (int i = L; i < gw; i++) for (int j = 0; j < T; j++) head &= At(o, i, j) == (cols.Px[j * 3000 + i - L] ^ 0x101010); for (int j = T; j < gh; j++) for (int i = 0; i < L; i++) side &= At(o, i, j) == (rows.Px[(j - T) * 200 + i] ^ 0x101010);
        long bad = (order == 1 ? Diff(o, L, T, t, 0, 0, gw - L, h - T) : Diff(o, L, T, t, 0, 0, w - L, gh - T)) + Diff(o, L, gh - h + T, t, 0, gh - h, gw - L, h - T) + Diff(o, gw - w + L, T, t, gw - w, 0, w - L, gh - T); Ok(o.Width == gw && o.Height == gh, $"{n}: размер {o.Width}×{o.Height} из {gw}×{gh}"); Ok(head, n + ": заголовки столбцов целиком"); Ok(side, n + ": номера строк целиком"); Ok(bad == 0, n + ": лишних точек " + bad); } }

    { var s = new Stitcher(W, H); s.Add(Shot(page, 0, 0, W, H)); s.Add(Shot(page, 0, 300, W, H)); bool lost = s.Add(Shot(page, 0, 3000, W, H)) == Stitcher.Step.Lost && s.Add(Shot(page, 0, 3300, W, H)) == Stitcher.Step.Lost, back = s.Add(Shot(page, 0, 150, W, H)) == Stitcher.Step.Moved; s.Add(Shot(page, 0, 700, W, H)); s.Add(Shot(page, 0, 1100, W, H)); var o = s.Finish(); Ok(lost && back && o.Height == 1100 + H && Diff(o, 0, 0, page, 0, 0, W, o.Height) == 0, "прокрутили слишком быстро и вернулись"); }
    { var s = new Stitcher(W, H); void Grey(uint[] f) => Box(f, W, 300, 500, 200, 120, 0xFFDDDDDD); s.Add(Shot(page, 0, 0, W, H)); s.Add(Shot(page, 0, 200, W, H, Grey)); for (int i = 0; i < 3; i++) s.Add(Shot(page, 0, 200, W, H)); s.Add(Shot(page, 0, 500, W, H)); var o = s.Finish(); Ok(Diff(o, 0, 0, page, 0, 0, W, o.Height) == 0, "картинка догрузилась после остановки"); }
    { var s = new Stitcher(W, H); void Ad(uint[] f, int k) => Box(f, W, 40, 60 + k % 7, 150, 60, 0xFFFFE0A0, 8 + k); bool still = true; s.Add(Shot(page, 0, 0, W, H, f => Ad(f, 0))); for (int k = 1; k < 9; k++) still &= s.Add(Shot(page, 0, 0, W, H, f => Ad(f, k))) == Stitcher.Step.Same; Ok(still && s.Height == H, "анимация на месте — не прокрутка"); }
    { var s = new Stitcher(W, H); s.Add(new uint[W * H]); s.Add(Shot(page, 0, 0, W, H)); Ok(s.Finish().Height == H, "пустой экран"); }
    { var big = new Page(3840, 6000, 21); const int h = 2000; var f = Enumerable.Range(0, 12).Select(i => Shot(big, 0, i * 300, 3840, h)).ToArray(); var s = new Stitcher(3840, h); var ms = new List<double>(); foreach (var x in f) { var sw = Stopwatch.StartNew(); s.Add(x); ms.Add(sw.Elapsed.TotalMilliseconds); } var t = Stopwatch.StartNew(); var o = s.Finish(); ms.Sort(); Console.WriteLine($"     длинный снимок 4K: кадр {ms[6]:F0} мс, сборка {o.Width}×{o.Height} {t.ElapsedMilliseconds} мс"); Ok(Diff(o, 0, 0, big, 0, 0, 3840, 3300 + h) == 0, "4K"); }
  }
}
