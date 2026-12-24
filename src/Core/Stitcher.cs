using System.Numerics;
using System.Runtime.InteropServices;

namespace FastClip;

/// <summary>
/// Склейка длинного снимка из кадров одной области экрана. Направление любое: вниз, вверх, вбок, по диагонали, с возвратами.
/// Сдвиг находят метки: неповторимые кусочки 32×8 точек. Каждая метка, найденная и в прошлом кадре, голосует за свой сдвиг.
/// Что при сдвиге осталось на месте (шапка, боковая панель, плавающая кнопка), попадает в снимок один раз.
/// Неподвижные края оцениваются дважды: с запасом (туда содержимое не кладём, иначе шапка впечатается в середину) и наверняка.
/// Полоска между двумя оценками идёт в запас и видна, только если ничего лучше для этого места не нашлось.
/// </summary>
public sealed class Stitcher(int w, int h)
{
    public enum Step { First, Same, Moved, Lost }
    public const long MaxArea = 150_000_000;

    const int MarkW = 32, MarkH = 8, Cell = 16;
    record struct Ins(int L, int T, int R, int B)
    {
        public static Ins Max(Ins a, Ins b) => new(Math.Max(a.L, b.L), Math.Max(a.T, b.T), Math.Max(a.R, b.R), Math.Max(a.B, b.B));
    }
    sealed class Frame(uint[] px, Dictionary<uint, int> marks) { public readonly uint[] Px = px; public readonly Dictionary<uint, int> Marks = marks; }

    Frame? _last, _first; uint[]? _calm;
    int _x, _y, _minX, _minY, _maxX, _maxY; // где левый верхний угол кадра на общем полотне
    bool _moved, _goneV, _goneH;
    Ins _v, _h, _hardV, _hardH;              // неподвижные края при движении по вертикали и по горизонтали: с запасом и наверняка
    readonly Count[] _colsV = new Count[w], _rowsH = new Count[h]; // итоги всех сдвигов: чем дальше, тем точнее видно, что стоит сбоку
    bool[] _firm = [];                       // те же клетки по одному сдвигу, до выравнивания в прямоугольники
    byte[] _still = [];                      // клетки кадра с неподвижным поверх содержимого: 2 — само, 1 — запас вокруг
    readonly Canvas _body = new(), _spare = new(), _under = new(), _top = new(), _bottom = new(), _left = new(), _right = new();
    readonly Dictionary<uint, (int x, int y)> _map = []; // метки всего снимка: по ним находим место, если потерялись
    const int Ambiguous = int.MinValue;

    public int W => w; public int H => h;
    public (int x, int y) At => (_x, _y);
    public int Width => _maxX - _minX + w;
    public int Height => _maxY - _minY + h;
    public bool Full => (long)Width * Height > MaxArea;
    /// <summary>Сколько точек прокручиваемой части видно за раз.</summary>
    public (int w, int h) View { get { var i = Ins.Max(_v, _h); return (w - i.L - i.R, h - i.T - i.B); } }

    /// <summary>Добавляет кадр (точки BGRA построчно). Массив переходит к склейке, менять его после этого нельзя.</summary>
    public Step Add(uint[] px)
    {
        if (px.Length != w * h) throw new ArgumentException("Размер кадра");
        Opaque(px);
        if (_last is null) { _first = _last = new(px, Marks(px)); return Step.First; }
        if (px.AsSpan().SequenceEqual(_last.Px)) { _calm = null; return Step.Same; }
        bool calm = _calm is not null && px.AsSpan().SequenceEqual(_calm); // кадр повторился: картинка устоялась
        if (calm && _calmStep != Step.Same) return _calmStep;
        _calm = px;
        var f = new Frame(px, Marks(px));

        var votes = new Dictionary<(int, int), int>();
        foreach (var (key, at) in f.Marks)
            if (at >= 0 && _last.Marks.TryGetValue(key, out int was) && was >= 0 && was != at)
                CollectionsMarshal.GetValueRefOrAddDefault(votes, (was % w - at % w, was / w - at / w), out _)++;
        foreach (var ((dx, dy), n) in votes.Where(v => v.Value >= 6).OrderByDescending(v => v.Value).Take(3))
            if ((_calmStep != Step.Lost || 2L * (w - Math.Abs(dx)) * (h - Math.Abs(dy)) >= (long)w * h) // потерялись: одинаковых полос и кнопок на странице много, верим только большому перекрытию
                && Measure(_last.Px, px, dx, dy) is { } m) { Move(f, _x + dx, _y + dy, dx, dy, m); return _calmStep = Step.Moved; }

        if (Unmoved(px))
        {
            // Место то же, но что-то изменилось: догрузилась картинка, погасла подсветка. Берём, когда успокоится
            if (!_moved) _first = _last = f; else if (calm) { Paint(f, overwrite: true); _last = f; }
            return _calmStep = Step.Same;
        }
        if (_moved && Locate(f) is { } p) { Move(f, p.x, p.y, 0, 0, new(default, default, [], [], [], [])); return _calmStep = Step.Moved; }
        return _calmStep = Step.Lost;
    }
    Step _calmStep;

    void Move(Frame f, int x, int y, int dx, int dy, Shift m)
    {
        if (dy != 0) { _v = Ins.Max(_v, m.Soft); _hardV = Ins.Max(_hardV, m.Hard); _goneV = true; }
        if (dx != 0) { _h = Ins.Max(_h, m.Soft); _hardH = Ins.Max(_hardH, m.Hard); _goneH = true; }
        if (dy != 0 && dx == 0) { Sum(_colsV, m.Cols); int l = Side(_colsV, false, true, m.Cells), r = Side(_colsV, true, true, m.Cells); _v = _v with { L = l, R = r }; _hardV = _hardV with { L = l, R = r }; }
        if (dx != 0 && dy == 0) { Sum(_rowsH, m.Rows); int t = Side(_rowsH, false, false, m.Cells), b = Side(_rowsH, true, false, m.Cells); _h = _h with { T = t, B = b }; _hardH = _hardH with { T = t, B = b }; }
        var still = m.Firm.Length > 0 ? Still(m.Firm, f.Px) : _still; // место нашли по меткам: плашки там же, где были
        if (!_moved) { _moved = true; _still = still; Paint(_last!, false); Edges(_last!, true, true, true, true); }
        _x = x; _y = y; _still = still; _last = f; if (m.Firm.Length > 0) _firm = m.Firm;
        Paint(f, false);
        Edges(f, y < _minY, y > _maxY, x < _minX, x > _maxX);
        _minX = Math.Min(_minX, x); _maxX = Math.Max(_maxX, x); _minY = Math.Min(_minY, y); _maxY = Math.Max(_maxY, y);
    }

    static void Sum(Count[] a, Count[] b) { for (int i = 0; i < a.Length; i++) { a[i].S += b[i].S; a[i].M += b[i].M; a[i].N += b[i].N; a[i].U += b[i].U; } }

    // ---------- метки ----------

    /// <summary>Метка выбирается по самому содержимому, поэтому после прокрутки выбираются те же кусочки. -1: кусочек в кадре не один.</summary>
    Dictionary<uint, int> Marks(uint[] px)
    {
        var all = new Dictionary<uint, int>();
        if (w < MarkW + 1 || h < MarkH + 1) return all;
        const int band = 64; int n = (h - MarkH + band) / band, cols = w - MarkW + 1;
        var found = new List<(uint, int)>[n];
        Parallel.For(0, n, b =>
        {
            var l = found[b] = [];
            int y0 = b * band, y1 = Math.Min(y0 + band, h - MarkH + 1);
            var rows = new uint[y1 - y0 + MarkH - 1][];
            for (int i = 0; i < rows.Length; i++) rows[i] = Across(px.AsSpan((y0 + i) * w, w));
            var sum = new uint[cols];
            for (int y = y0; y < y1; y++)
            {
                Array.Clear(sum);
                for (int j = 0; j < MarkH; j++) AddRow(sum, rows[y - y0 + j], Down[j]);
                uint prev = 0;
                for (int x = 0; x < cols; x++)
                {
                    uint v = sum[x] * 0x9E3779B1;
                    if (v == prev) continue; // ровный фон и сплошные линии
                    prev = v;
                    if (v >> 27 == 0 && Busy(px, x, y)) l.Add((sum[x], y * w + x));
                }
            }
        });
        foreach (var l in found) foreach (var (k, at) in l) if (!all.TryAdd(k, at)) all[k] = -1;
        return all;
    }

    static readonly uint[] Down = [0x2545F491, 0x6C8E9CF5, 0x1B873593, 0xCC9E2D51, 0x85EBCA6B, 0xC2B2AE35, 0x27D4EB2F, 0x165667B1];
    static readonly uint[] Mix = [0x01000193, 0x5BD1E995, 0x9E3779B9, 0xA54FF53A | 1, 0x510E527F];

    /// <summary>Свёртка 32 соседних точек в одно число удвоением: 2, 4, 8, 16, 32.</summary>
    uint[] Across(ReadOnlySpan<uint> row)
    {
        var t = row.ToArray();
        for (int k = 0, s = 1; k < 5; k++, s *= 2)
        {
            int end = w - 2 * s + 1, x = 0; var m = new Vector<uint>(Mix[k]);
            for (; x + Vector<uint>.Count <= end; x += Vector<uint>.Count) (new Vector<uint>(t, x) * m + new Vector<uint>(t, x + s)).CopyTo(t, x);
            for (; x < end; x++) t[x] = t[x] * Mix[k] + t[x + s];
        }
        return t;
    }

    static void AddRow(uint[] sum, uint[] row, uint k)
    {
        int x = 0; var m = new Vector<uint>(k);
        for (; x + Vector<uint>.Count <= sum.Length; x += Vector<uint>.Count) (new Vector<uint>(sum, x) + new Vector<uint>(row, x) * m).CopyTo(sum, x);
        for (; x < sum.Length; x++) sum[x] += row[x] * k;
    }

    bool Busy(uint[] px, int x, int y)
    {
        int n = 0;
        for (int j = 0; j < MarkH; j++) { int i = (y + j) * w + x; for (int k = 1; k < MarkW; k++) if (px[i + k] != px[i + k - 1] && ++n >= 8) return true; }
        return false;
    }

    // ---------- что сдвинулось, а что осталось ----------

    struct Count { public int S, M, N, U; } // на месте · сдвинулось · ни то ни другое · новое, сравнить не с чем
    sealed class Counts(int w, int h) { public readonly Count[] Rows = new Count[h], Cols = new Count[w], Cells = new Count[(w / Cell + 1) * (h / Cell + 1)]; }

    sealed record Shift(Ins Soft, Ins Hard, Count[] Cols, Count[] Rows, Count[] Cells, bool[] Firm);

    /// <summary>Проверяет сдвиг по точкам и находит неподвижные края. null: сдвиг не подтвердился.</summary>
    Shift? Measure(uint[] was, uint[] now, int dx, int dy)
    {
        // Плотная боковая панель перевесила бы строки, а высокая шапка столбцы, поэтому уточняем по очереди
        Ins ins = default, hard = default; Counts c = null!; Count[] rows = [], cols = [], cells = [], whole = [];
        for (int pass = 0; pass < 3; pass++)
        {
            c = Tally(was, now, dx, dy, pass == 1 ? ins with { T = 0, B = 0 } : ins with { L = 0, R = 0 }); // меряем одну ось, другую уже сузили
            if (pass == 0) whole = c.Cells; // без вычета краёв: кнопка у края не должна остаться половинкой
            if (pass == (dy == 0 ? 1 : 2)) cells = c.Cells;
            if (pass != 1)
            {
                hard = dx != 0 ? hard with { L = Edge(c.Cols, false, true, true), R = Edge(c.Cols, true, true, true) } : hard with { L = Side(c.Cols, false, true, c.Cells), R = Side(c.Cols, true, true, c.Cells) }; cols = c.Cols;
                ins = ins with { L = dx == 0 ? hard.L : Edge(c.Cols, false, false, dx != 0), R = dx == 0 ? hard.R : Edge(c.Cols, true, false, dx != 0) };
            }
            else
            {
                hard = dy != 0 ? hard with { T = Edge(c.Rows, false, true, true), B = Edge(c.Rows, true, true, true) } : hard with { T = Side(c.Rows, false, false, c.Cells), B = Side(c.Rows, true, false, c.Cells) }; rows = c.Rows;
                ins = ins with { T = dy == 0 ? hard.T : Edge(c.Rows, false, false, dy != 0), B = dy == 0 ? hard.B : Edge(c.Rows, true, false, dy != 0) };
            }
        }
        int cw = w - ins.L - ins.R, ch = h - ins.T - ins.B;
        if (cw < 24 || ch < 24 || (long)cw * ch * 10 < (long)w * h) return null; // шевельнулась мелочь, а не содержимое
        long m = 0, n = 0, s = 0;
        c = Tally(was, now, dx, dy, ins);
        for (int y = ins.T; y < h - ins.B; y++) { m += c.Rows[y].M; n += c.Rows[y].N; s += c.Rows[y].S; }
        if (m < 40 || m < s || m * 10 < (m + n) * 6) return null;

        static bool Firm(in Count k) => k.S >= 6 && k.S * 2 > k.M + k.U;
        // У ровной плашки границ внутри нет. Её выдаёт другое: точка прежняя, хотя при таком сдвиге на её месте было бы иное содержимое
        int gw = w / Cell + 1, gh = h / Cell + 1; var sharp = new bool[cells.Length]; for (int i = 0; i < sharp.Length; i++) sharp[i] = Firm(cells[i]) || Firm(whole[i]);
        bool Near(int cx, int cy) { if (_still.Length > 0 && _still[cy * gw + cx] != 0) return true; for (int y = Math.Max(0, cy - 1); y <= Math.Min(gh - 1, cy + 1); y++) for (int x = Math.Max(0, cx - 1); x <= Math.Min(gw - 1, cx + 1); x++) if (sharp[y * gw + x]) return true; return false; }
        var firm = (bool[])sharp.Clone();
        Parallel.For(0, firm.Length, i =>
        {
            if (firm[i]) return; int odd = 0, all = 0;
            for (int y = i / gw * Cell + 2; y < Math.Min(h, (i / gw + 1) * Cell); y += 4) for (int x = i % gw * Cell + 2; x < Math.Min(w, (i % gw + 1) * Cell); x += 4)
            {
                uint c = now[y * w + x]; int fx = x + dx, fy = y + dy; all++;
                if (was[y * w + x] != c) return;
                if (fx >= ins.L && fx < w - ins.R && fy >= ins.T && fy < h - ins.B && was[fy * w + fx] != c && !Near(fx / Cell, fy / Cell)) odd++; // плашка сама не едет, её места в прогнозе не в счёт
            }
            firm[i] = all > 0 && (odd * 4 >= all * 3 || _firm.Length > 0 && _firm[i] && cells[i].M <= cells[i].S); // однажды найденная плашка остаётся ею, пока клетка не изменится
        });
        return new(Ins.Max(ins, hard), hard, cols, rows, cells, firm);
    }

    /// <summary>Клетки кадра, где поверх содержимого лежит неподвижное. Шапка и панель не в счёт: они заняли бы полкадра.</summary>
    byte[] Still(bool[] firm, uint[] px)
    {
        int gw = w / Cell + 1, gh = h / Cell + 1; var still = new byte[gw * gh]; var sure = Ins.Max(_hardV, _hardH);
        // только клетки целиком вне краёв: иначе плашка слипнется с шапкой в одно большое пятно
        int l0 = (sure.L + Cell - 1) / Cell, t0 = (sure.T + Cell - 1) / Cell, r0 = sure.R == 0 ? gw - 1 : (w - sure.R) / Cell - 1, b0 = sure.B == 0 ? gh - 1 : (h - sure.B) / Cell - 1;
        bool On(int x, int y) => firm[y * gw + x] && x >= l0 && x <= r0 && y >= t0 && y <= b0;
        for (int y = 0; y < gh; y++) for (int x = 0; x < gw; x++) if (On(x, y))
            for (int v = Math.Max(0, y - 1); v <= Math.Min(gh - 1, y + 1); v++) for (int u = Math.Max(0, x - 1); u <= Math.Min(gw - 1, x + 1); u++) still[v * gw + u] = (byte)(On(u, v) ? 2 : 1);
        var flat = new uint[gw * gh]; // цвет ровной клетки, 0 — клетка с рисунком
        Parallel.For(0, flat.Length, i =>
        {
            int x0 = i % gw * Cell, y0 = i / gw * Cell; if (x0 >= w || y0 >= h) return; uint c = px[y0 * w + x0];
            for (int y = y0; y < Math.Min(h, y0 + Cell); y += 3) if (px.AsSpan(y * w + x0, Math.Min(Cell, w - x0)).ContainsAnyExcept(c)) return;
            flat[i] = c;
        });
        Boxes(still, flat, gw, gh, l0, t0, r0, b0);
        return still;
    }

    /// <summary>Плавающие кнопки и плашки прямоугольные, а внутри бывают ровными: закрываем их целиком.</summary>
    static void Boxes(byte[] all, uint[] flat, int gw, int gh, int l0, int t0, int r0, int b0)
    {
        static uint Most(IEnumerable<uint> c) => c.Where(a => a != 0).GroupBy(a => a).MaxBy(g => g.Count())?.Key ?? 0;
        var page = flat.Where(a => a != 0).GroupBy(a => a).Where(g => g.Count() * 12 > flat.Length).Select(g => g.Key).ToHashSet(); var still = Array.ConvertAll(all, a => a != 0); var seen = new bool[still.Length]; var q = new Stack<int>();
        for (int i = 0; i < still.Length; i++)
        {
            if (!still[i] || seen[i]) continue;
            int l = gw, t = gh, r = 0, b = 0; q.Push(i); seen[i] = true;
            while (q.TryPop(out int c))
            {
                int x = c % gw, y = c / gw; l = Math.Min(l, x); r = Math.Max(r, x); t = Math.Min(t, y); b = Math.Max(b, y);
                if (x > 0 && still[c - 1] && !seen[c - 1]) { seen[c - 1] = true; q.Push(c - 1); }
                if (x < gw - 1 && still[c + 1] && !seen[c + 1]) { seen[c + 1] = true; q.Push(c + 1); }
                if (y > 0 && still[c - gw] && !seen[c - gw]) { seen[c - gw] = true; q.Push(c - gw); }
                if (y < gh - 1 && still[c + gw] && !seen[c + gw]) { seen[c + gw] = true; q.Push(c + gw); }
            }
            // ровное поле плашки движением себя не выдаёт: тянем прямоугольник, пока рядом тот же цвет и это не фон страницы
            int cl = l + 1, ct = t + 1, cr = r - 1, cb = b - 1;
            uint own = cr < cl || cb < ct ? 0 : Most(Enumerable.Range(t, b - t + 1).SelectMany(y => Enumerable.Range(y * gw + l, r - l + 1)).Select(c => page.Contains(flat[c]) ? 0 : flat[c]));
            if (own != 0)
            {
                bool Row(int y) { int n = 0; for (int x = cl; x <= cr; x++) if (flat[y * gw + x] == own) n++; return n * 5 >= (cr - cl + 1) * 3; }
                bool Col(int x) { int n = 0; for (int y = ct; y <= cb; y++) if (flat[y * gw + x] == own) n++; return n * 5 >= (cb - ct + 1) * 3; }
                while (ct > t0 && Row(ct - 1)) ct--; while (cb < b0 && Row(cb + 1)) cb++; while (cl > l0 && Col(cl - 1)) cl--; while (cr < r0 && Col(cr + 1)) cr++;
                if ((cr - cl + 3) * (cb - ct + 3) * 5 <= gw * gh) { l = Math.Min(l, cl - 1); t = Math.Min(t, ct - 1); r = Math.Max(r, cr + 1); b = Math.Max(b, cb + 1); }
            }
            if ((r - l + 1) * (b - t + 1) * 5 > gw * gh) continue; // слишком большое, чтобы быть кнопкой
            // запас нужен круглым кнопкам: край у них почти без границ. Где плашка уходит под шапку или панель, края у неё нет
            int il = l < l0 ? -1 : l, it = t < t0 ? -1 : t, ir = r > r0 ? gw : r, ib = b > b0 ? gh : b;
            for (int y = Math.Max(0, t - 1); y <= Math.Min(gh - 1, b + 1); y++) for (int x = Math.Max(0, l - 1); x <= Math.Min(gw - 1, r + 1); x++)
                all[y * gw + x] = Math.Max(all[y * gw + x], (byte)(x > il && x < ir && y > it && y < ib ? 2 : 1));
        }
    }

    /// <summary>Несколько точек подряд равны соседям слева и сверху: большая часть экрана такая, пропускаем её разом.</summary>
    bool Flat(uint[] px, int i, int left) => left >= Vector<uint>.Count && new Vector<uint>(px, i) is var v && v == new Vector<uint>(px, i - 1) && v == new Vector<uint>(px, i - w);

    /// <summary>Считаем только точки на границах цвета: ровный фон ничего не говорит о движении, как и линия вдоль него.</summary>
    Counts Tally(uint[] was, uint[] now, int dx, int dy, Ins ins)
    {
        var all = new Counts(w, h); int gw = w / Cell + 1; const int band = Cell * 4; int shift = dy * w + dx;
        Parallel.For(0, (h + band - 1) / band, () => new Count[w], (b, _, cols) =>
        {
            for (int y = Math.Max(Math.Max(1, ins.T), b * band); y < Math.Min(h - ins.B, (b + 1) * band); y++)
            {
                bool oy = y + dy >= Math.Max(1, ins.T) && y + dy < h - ins.B; ref var r = ref all.Rows[y];
                for (int x = Math.Max(1, ins.L); x < w - ins.R; x++)
                {
                    int i = y * w + x;
                    if (Flat(now, i, w - ins.R - x)) { x += Vector<uint>.Count - 1; continue; }
                    uint c = now[i], l = now[i - 1], u = now[i - w];
                    if ((dx == 0 || c == l) && (dy == 0 || c == u)) continue;
                    bool s = was[i] == c && was[i - 1] == l && was[i - w] == u, over = oy && x + dx >= Math.Max(1, ins.L) && x + dx < w - ins.R;
                    bool m = over && was[i + shift] == c && was[i + shift - 1] == l && was[i + shift - w] == u;
                    if (s && m) continue;
                    ref var k = ref cols[x]; ref var g = ref all.Cells[y / Cell * gw + x / Cell];
                    if (s) { r.S++; k.S++; g.S++; } else if (m) { r.M++; k.M++; g.M++; } else if (over) { r.N++; k.N++; g.N++; } else { r.U++; k.U++; g.U++; }
                }
            }
            return cols;
        }, cols => { lock (all) for (int x = 0; x < w; x++) { ref var a = ref all.Cols[x]; a.S += cols[x].S; a.M += cols[x].M; a.N += cols[x].N; a.U += cols[x].U; } });
        return all;
    }

    /// <summary>Ширина неподвижной полосы от края: где перевес неподвижного над сдвинувшимся наибольший.
    /// hard: только если сдвинувшегося внутри почти нет.</summary>
    static int Edge(Count[] line, bool fromEnd, bool hard, bool main)
    {
        int n = line.Length, best = 0; long sum = 0, max = 0, s = 0, m = 0;
        for (int i = 0; i < n * 8 / 10; i++)
        {
            ref var c = ref line[fromEnd ? n - 1 - i : i];
            sum += 4L * (c.S - c.M - c.U) + c.N; s += c.S; m += c.M + c.U;
            // наверняка: прибавка должна быть заметной, иначе к панели прилипнут пустые поля содержимого
            if (hard ? s >= 30 && m * 33 <= s && sum > max && (best == 0 || (sum - max) * 8 * best > max * (i + 1 - best)) : sum > max && sum >= 32) { max = sum; best = i + 1; }
        }
        // main: край поперёк движения. Граница видна уже на первой строке за шапкой: сравниваем с соседом сверху и слева
        return best > 0 && main && !fromEnd ? best - 1 : best;
    }

    /// <summary>Край вдоль движения. Плавающая кнопка у края — ещё не панель: панель начинается у самого края или тянется вдоль него.</summary>
    int Side(Count[] line, bool fromEnd, bool cols, Count[] cells)
    {
        int e = Edge(line, fromEnd, true, false), n = line.Length, gw = w / Cell + 1, gh = h / Cell + 1; if (e == 0) return 0;
        for (int i = 0; i < Math.Min(28, e); i++) if (line[fromEnd ? n - 1 - i : i].S > 4) return e;
        int a = (fromEnd ? n - e : 0) / Cell, b = (fromEnd ? n - 1 : e - 1) / Cell, along = cols ? gh : gw, hit = 0;
        for (int k = 0; k < along; k++) { int s = 0; for (int j = a; j <= b; j++) s += cells[cols ? k * gw + j : j * gw + k].S; if (s >= 4) hit++; }
        return hit * 8 >= along ? e : 0;
    }

    /// <summary>Полоса прокрутки у дальнего края: ползунок едет, но не вместе с содержимым.</summary>
    static int Bar(Count[] line)
    {
        int n = line.Length, last = 0; long own = 0;
        for (int i = 0; i < Math.Min(40, n); i++)
        {
            ref var c = ref line[n - 1 - i];
            if (c.M > 0) break;
            if (last > 0 && i - last >= 3) break; // за ползунком уже содержимое
            if (c.N == 0) continue;
            own += c.N; last = i + 1;
        }
        return own >= 8 ? last : 0;
    }

    /// <summary>Кадр на том же месте: в прокручиваемой части большинство границ не сдвинулось.</summary>
    bool Unmoved(uint[] px)
    {
        long s = 0, n = 0; var ins = Ins.Max(_v, _h); var was = _last!.Px;
        for (int y = Math.Max(1, ins.T); y < h - ins.B; y++) for (int x = Math.Max(1, ins.L); x < w - ins.R; x++)
        {
            int i = y * w + x; if (Flat(px, i, w - ins.R - x)) { x += Vector<uint>.Count - 1; continue; }
            uint c = px[i];
            if (c == px[i - 1] && c == px[i - w]) continue;
            n++; if (was[i] == c && was[i - 1] == px[i - 1] && was[i - w] == px[i - w]) s++;
        }
        return n == 0 || s * 2 >= n;
    }

    /// <summary>Потерялись (прокрутили слишком быстро): ищем кадр по меткам всего снимка.</summary>
    (int x, int y)? Locate(Frame f)
    {
        var votes = new Dictionary<(int, int), int>();
        foreach (var (key, at) in f.Marks)
            if (at >= 0 && _map.TryGetValue(key, out var p) && p.x != Ambiguous) CollectionsMarshal.GetValueRefOrAddDefault(votes, (p.x - at % w, p.y - at / w), out _)++;
        var top = votes.OrderByDescending(v => v.Value).Take(2).ToArray();
        if (top.Length == 0 || top[0].Value < 8 || top.Length > 1 && top[1].Value * 3 > top[0].Value) return null;
        var (x0, y0) = top[0].Key; var ins = Ins.Max(_v, _h); long same = 0, n = 0, area = 0, seen = 0;
        for (int y = ins.T; y < h - ins.B; y += 3) for (int x = ins.L + 1; x < w - ins.R; x++)
        {
            if (x % 16 == 0) { area++; if (_body[x0 + x, y0 + y] != 0) seen++; }
            uint c = f.Px[y * w + x]; if (c == f.Px[y * w + x - 1]) continue;
            uint have = _body[x0 + x, y0 + y]; if (have == 0) continue;
            n++; if (have == c) same++;
        }
        if (n < 60 || same * 100 < n * 85 || seen * 2 < area) return null;
        // похожая таблица из другого раздела совпадает линиями и частью слов: проверяем, что совпало большинство меток
        int due = 0; foreach (var (key, at) in f.Marks) if (at >= 0 && _body[x0 + at % w + MarkW / 2, y0 + at / w + MarkH / 2] != 0 && !(_map.TryGetValue(key, out var p) && p.x == Ambiguous)) due++;
        return top[0].Value * 2 >= due ? (x0, y0) : null;
    }

    // ---------- полотно ----------

    /// <summary>Кладёт прокручиваемую часть кадра. Клетки с неподвижным поверх уходят в запас: под ними содержимое покажет другой кадр.</summary>
    void Paint(Frame f, bool overwrite)
    {
        var ins = Ins.Max(_v, _h); int gw = w / Cell + 1;
        for (int y = ins.T; y < h - ins.B; y++)
            for (int x = ins.L; x < w - ins.R;)
            {
                byte still = _still[y / Cell * gw + x / Cell]; int e = x;
                do e = Math.Min((e / Cell + 1) * Cell, w - ins.R); while (e < w - ins.R && _still[y / Cell * gw + e / Cell] == still);
                (still switch { 0 => _body, 1 => _spare, _ => _under }).Put(_x + x, _y + y, f.Px.AsSpan(y * w + x, e - x), overwrite || still == 2);
                x = e;
            }
        var sure = Ins.Max(_hardV, _hardH);
        for (int y = sure.T; y < h - sure.B; y++)
        {
            void Ring(int x, int x1)
            {
                while (x < x1)
                {
                    int e = Math.Min((x / Cell + 1) * Cell, x1); byte still = _still[y / Cell * gw + x / Cell];
                    (still == 0 ? _spare : _under).Put(_x + x, _y + y, f.Px.AsSpan(y * w + x, e - x), still == 2); x = e;
                }
            }
            if (y < ins.T || y >= h - ins.B) Ring(sure.L, w - sure.R); else { Ring(sure.L, ins.L); Ring(w - ins.R, w - sure.R); }
        }
        foreach (var (key, at) in f.Marks)
        {
            int x = at % w, y = at / w;
            if (at < 0 || x < ins.L || x + MarkW > w - ins.R || y < ins.T || y + MarkH > h - ins.B || _still[y / Cell * gw + x / Cell] != 0) continue;
            var p = (_x + x, _y + y);
            if (!_map.TryAdd(key, p) && _map[key] != p) _map[key] = (Ambiguous, 0);
        }
    }

    // Полоса «едет», если вдоль неё содержимое двигалось: заголовки столбцов таблицы при прокрутке вбок. Шапка сайта стоит всегда
    static bool Rides(bool gone, int along, int across) => gone && along * 3 < across;

    (bool t, bool b, bool l, bool r) Riding => (Rides(_goneH, _hardH.T, _hardV.T), Rides(_goneH, _hardH.B, _hardV.B), Rides(_goneV, _hardV.L, _hardH.L), Rides(_goneV, _hardV.R, _hardH.R));

    void Edges(Frame f, bool top, bool bottom, bool left, bool right)
    {
        var i = Ins.Max(_v, _h);
        void Strip(Canvas c, int x0, int y0, int cw, int ch, int px, int py, bool rides, bool outer)
        {
            if (cw <= 0 || ch <= 0 || !(rides || outer)) return;
            if (outer && !rides) c.Clear();
            for (int y = 0; y < ch; y++) c.Put(px, py + y, f.Px.AsSpan((y0 + y) * w + x0, cw), outer);
        }
        var (rt, rb, rl, rr) = Riding;
        // Низ оценён с запасом, а боковая панель может идти до самого края окна: тянем её, пока поперёк не встретится граница
        int Tail(int x0, int cw, bool rides)
        {
            int y = h - i.B; if (rides || cw <= 0) return y;
            for (; y < h; y++) { int n = 0; for (int x = x0; x < x0 + cw; x++) if (f.Px[y * w + x] != f.Px[(y - 1) * w + x]) n++; if (n * 10 >= cw * 6) break; }
            return y;
        }
        // едущая полоса идёт между боковыми, стоящая занимает всю ширину кадра
        int far = _goneH && !rr ? i.R : 0; // при прокрутке вбок правый край уезжает к концу снимка вместе со своими углами
        bool Lane(int x) { int n = 0; for (int y = 0; y < h; y++) if (f.Px[y * w + x] == f.Px[y * w + w - 1]) n++; return n * 100 >= h * 95; }
        while (far is > 0 and < 40 && Lane(w - far - 1)) far++; // ползунок уже своей дорожки
        Strip(_top, rt ? i.L : 0, 0, rt ? w - i.L - i.R : w - far, i.T, _x + (rt ? i.L : 0), 0, rt, top);
        Strip(_bottom, rb ? i.L : 0, h - i.B, rb ? w - i.L - i.R : w - far, i.B, _x + (rb ? i.L : 0), -i.B, rb, bottom);
        Strip(_left, 0, i.T, i.L, Tail(0, i.L, rl) - i.T, 0, _y + i.T, rl, left || !rl && top); // стоящая панель остаётся у верхнего края снимка
        int from = far > 0 && !rt ? 0 : i.T, to = far > 0 && !rb ? h : Tail(w - i.R, i.R, rr);
        Strip(_right, w - i.R, from, i.R, to - from, -i.R, _y + from, rr, right || !rr && top);
    }

    // ---------- итог ----------

    public Pixels Finish()
    {
        if (_last is null) throw new InvalidOperationException("Нет кадров");
        if (!_moved) return new(w, h, MemoryMarshal.AsBytes(_last.Px.AsSpan()).ToArray(), false);
        var i = Ins.Max(_v, _h);
        int cutR = Bar(_colsV), cutB = Bar(_rowsH); var px = _last.Px;
        // ползунок уже дорожки: добираем столбцы, одинаковые с крайним
        bool SameCol(int x) { int n = 0; for (int y = i.T; y < h - i.B; y++) if (px[y * w + x] == px[y * w + w - 1]) n++; return n * 100 >= (h - i.T - i.B) * 95; }
        bool SameRow(int y) { int n = 0; for (int x = i.L; x < w - i.R; x++) if (px[y * w + x] == px[(h - 1) * w + x]) n++; return n * 100 >= (w - i.L - i.R) * 95; }
        static int Track(int cut, Func<int, bool> same) { int e = cut; while (e is > 0 and < 40 && same(e)) e++; return e < 40 ? e : cut; }
        // Полоса поперёк движения стоит на месте. От строки состояния её отличает пустота: вдоль неё только концы ползунка и стрелки
        int Idle(int len, Func<int, int, uint> at)
        {
            uint track = at(0, 0); int e = 0; bool thumb = false;
            for (; e <= 28 && at(e, 0) == track; e++) { int n = 0; for (int k = 1; k < len; k++) if (at(e, k) != at(e, k - 1)) n++; if (n > 14) break; thumb |= n > 0; }
            return thumb && e is >= 8 and <= 28 ? e : 0;
        }
        if (cutR == 0 && _goneH && _hardH.R > 0) cutR = Idle(h, (a, k) => px[k * w + w - 1 - a]);
        if (cutB == 0 && _goneV && _hardV.B > 0) cutB = Idle(w, (a, k) => px[(h - 1 - a) * w + k]);
        cutR = Track(cutR, k => SameCol(w - k - 1)); cutB = Track(cutB, k => SameRow(h - k - 1));
        int ow = Width - cutR, oh = Height - cutB, y1 = _maxY + h;
        uint back = _body.Common();
        var o = new byte[checked((long)ow * oh * 4)];
        var ride = Riding; var sure = Ins.Max(_hardV, _hardH);
        // Шапка и панель тянутся дальше своим фоном: у каждой строки и у каждого столбца он свой
        var sides = Enumerable.Range(0, i.L).Select(x => ride.l ? 0 : _left.Common(x, x + 1, _minY - h, _maxY + 2 * h)).ToArray();
        var tops = Enumerable.Range(0, i.T).Select(y => ride.t ? 0 : _top.Common(_minX - w, _maxX + 2 * w, y, y + 1)).ToArray();
        var ends = Enumerable.Range(-i.B, i.B).Select(y => ride.b ? 0 : _bottom.Common(_minX - w, _maxX + 2 * w, y, y + 1)).ToArray();
        // Место, которое всё время было закрыто плашкой или кнопкой, берём целиком из одного кадра: иначе она размажется
        void Whole(Frame f, int fx, int fy, int y, Span<uint> row)
        {
            // у крайнего кадра шапка и так на своём месте, у остальных её брать нельзя
            bool lead = fx == _minX && fy == _minY && (f == _first || (fx, fy) != (0, 0)), end = fx == _maxX && fy == _maxY && (f == _first || (fx, fy) != (0, 0));
            int v = y - fy; if (v < (lead ? 0 : sure.T) || v >= h - (end ? 0 : Math.Max(sure.B, cutB))) return;
            for (int x = lead ? 0 : sure.L; x < w - (end ? 0 : Math.Max(sure.R, cutR)); x++) { int to = fx + x - _minX; if (to < row.Length && row[to] == 0) row[to] = f.Px[v * w + x]; }
        }
        Parallel.For(0, oh, r =>
        {
            int y = _minY + r; var row = MemoryMarshal.Cast<byte, uint>(o.AsSpan((int)((long)r * ow * 4), ow * 4));
            for (int pass = 0; pass < 2; pass++) // стоящие края поверх содержимого, едущие дополняют его
            {
                bool rides = pass == 1;
                if (r < i.T && ride.t == rides) _top.Fill(_minX, r, row);
                if (y1 - y <= i.B && ride.b == rides) _bottom.Fill(_minX, y - y1, row);
                if (ride.l == rides) _left.Fill(0, y, row[..Math.Min(i.L, ow)]);
                if (cutR < i.R && ride.r == rides) _right.Fill(-i.R, y, row[(Width - i.R)..]);
                if (!rides) _body.Fill(_minX, y, row);
            }
            _spare.Fill(_minX, y, row); Whole(_first!, 0, 0, y, row); Whole(_last, _x, _y, y, row); _under.Fill(_minX, y, row);
            for (int x = 0; x < Math.Min(i.L, ow); x++) if (row[x] == 0) row[x] = sides[x];
            if (r < i.T) row.Replace(0u, tops[r]); else if (y1 - y <= i.B) row.Replace(0u, ends[y - y1 + i.B]);
            row.Replace(0u, back);
        });
        return new(ow, oh, o, false);
    }

    static void Opaque(uint[] px)
    {
        var v = MemoryMarshal.Cast<uint, Vector<uint>>(px.AsSpan()); var a = new Vector<uint>(0xFF000000);
        for (int i = 0; i < v.Length; i++) v[i] |= a;
        for (int i = v.Length * Vector<uint>.Count; i < px.Length; i++) px[i] |= 0xFF000000;
    }

    /// <summary>Полотно, которое растёт в любую сторону: плитки 256×256. Ноль — ещё не закрашено.</summary>
    sealed class Canvas
    {
        const int Bits = 8, Size = 1 << Bits;
        readonly Dictionary<(int, int), uint[]> _tiles = [];

        public uint this[int x, int y] => _tiles.TryGetValue((x >> Bits, y >> Bits), out var t) ? t[(y & Size - 1) << Bits | x & Size - 1] : 0;
        public void Clear() => _tiles.Clear();

        public void Put(int x, int y, ReadOnlySpan<uint> s, bool overwrite)
        {
            while (s.Length > 0)
            {
                int at = x & Size - 1, n = Math.Min(s.Length, Size - at);
                ref var t = ref CollectionsMarshal.GetValueRefOrAddDefault(_tiles, (x >> Bits, y >> Bits), out _); t ??= new uint[Size * Size];
                var d = t.AsSpan((y & Size - 1) << Bits | at, n);
                if (overwrite) s[..n].CopyTo(d); else for (int i = 0; i < n; i++) if (d[i] == 0) d[i] = s[i];
                s = s[n..]; x += n;
            }
        }

        /// <summary>Дополняет строку: закрашивает в ней только пустые точки.</summary>
        public void Fill(int x, int y, Span<uint> row)
        {
            while (row.Length > 0)
            {
                int at = x & Size - 1, n = Math.Min(row.Length, Size - at);
                if (_tiles.TryGetValue((x >> Bits, y >> Bits), out var t))
                {
                    var s = t.AsSpan((y & Size - 1) << Bits | at, n);
                    for (int i = 0; i < n; i++) if (row[i] == 0) row[i] = s[i];
                }
                row = row[n..]; x += n;
            }
        }

        /// <summary>Самый частый цвет: им заполняются места, которых не показал ни один кадр.</summary>
        public uint Common(int x0, int x1, int y0, int y1)
        {
            var n = new Dictionary<uint, int>();
            for (int ty = y0 >> Bits; ty <= y1 - 1 >> Bits; ty++) for (int tx = x0 >> Bits; tx <= x1 - 1 >> Bits; tx++) if (_tiles.TryGetValue((tx, ty), out var t))
                for (int y = Math.Max(y0, ty << Bits); y < Math.Min(y1, ty + 1 << Bits); y++) for (int x = Math.Max(x0, tx << Bits); x < Math.Min(x1, tx + 1 << Bits); x++)
                    if (t[(y & Size - 1) << Bits | x & Size - 1] is var c and not 0) CollectionsMarshal.GetValueRefOrAddDefault(n, c, out _)++;
            return n.Count == 0 ? 0 : n.MaxBy(k => k.Value).Key;
        }

        public uint Common()
        {
            var n = new Dictionary<uint, int>();
            foreach (var t in _tiles.Values) for (int i = 0; i < t.Length; i += 13) if (t[i] != 0) CollectionsMarshal.GetValueRefOrAddDefault(n, t[i], out _)++;
            return n.Count == 0 ? 0 : n.MaxBy(k => k.Value).Key;
        }
    }
}
