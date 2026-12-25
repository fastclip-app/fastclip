using System.Diagnostics;
using System.Numerics;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.Foundation;

namespace FastClip.UI;

/// <summary>
/// Список с постоянным числом элементов. ListView не подходит: после 2 097 152 точек высоты (≈47 тысяч строк) он обрезает строки.
/// Здесь прокрутка — это номер строки, поэтому миллион записей стоит столько же, сколько десять.
/// Список растёт снизу вверх: запись 0, самая свежая, в правом нижнем углу; FirstRow — номер нижней видимой строки.
/// Элементы ходят по кругу: при прокрутке заполняются только появившиеся строки, остальные лишь сдвигаются (Translation, без раскладки).
/// </summary>
public sealed partial class RowsPanel : Panel
{
    double _wanted = 36, _pos, _to; bool _jump; long _asked, _last;
    /// <summary>Не меньше заданной: строки делят высоту поровну, под последней не остаётся пустой полосы.</summary>
    public double RowHeight => ActualHeight < 1 ? _wanted : ActualHeight / VisibleRows;
    public int Columns { get; private set; } = 1;
    public int Count { get; private set; }
    public int FirstRow => (int)Math.Floor(_pos + 1e-6);
    /// <summary>Место с долями строки: во время плавной прокрутки список стоит между строками.</summary>
    public double Position => _pos;
    public bool Moving { get; private set; }
    public int VisibleRows => Math.Max(1, (int)(ActualHeight / _wanted));
    public int TotalRows => (Count + Columns - 1) / Columns;
    public int MaxFirst => Math.Max(0, TotalRows - VisibleRows);
    public Func<FrameworkElement>? Make;
    public Action<FrameworkElement, int>? Fill;
    public event Action? Scrolled;
    readonly List<FrameworkElement> _pool = []; // свои ссылки: приводить типы WinRT под NativeAOT лишний раз не нужно
    int[] _shown = [];                          // какая запись сейчас в элементе, -1 — никакая
    static readonly bool Smooth = new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    public RowsPanel() => SizeChanged += (_, e) => { Clip = new RectangleGeometry { Rect = new(0, 0, e.NewSize.Width, e.NewSize.Height) }; Rebuild(); };

    public void Setup(double rowHeight, int columns, Func<FrameworkElement> make) { Stop(); _wanted = rowHeight; Columns = columns; Make = make; Children.Clear(); _pool.Clear(); _pos = _to = 0; Rebuild(); }

    void Rebuild()
    {
        if (Make is null || ActualHeight < 1) return;
        int need = (VisibleRows + 1) * Columns; // лишняя строка нужна, пока список стоит между строками
        while (_pool.Count < need) { var e = Make(); _pool.Add(e); Children.Add(e); }
        while (_pool.Count > need) { _pool.RemoveAt(_pool.Count - 1); Children.RemoveAt(Children.Count - 1); }
        _shown = new int[need];
        InvalidateMeasure(); InvalidateArrange(); foreach (var e in _pool) e.InvalidateMeasure();
        Update(Count, FirstRow);
    }

    /// <summary>Сразу показывает список с этой строки.</summary>
    public void Update(int count, int top)
    {
        Stop(); Count = count; _pos = _to = Math.Clamp(top, 0, MaxFirst);
        Refresh();
        Scrolled?.Invoke();
    }

    /// <summary>Плавно сдвигает список на столько строк, можно с долями.</summary>
    public void Nudge(double rows)
    {
        if (!Smooth) { Update(Count, (int)Math.Round(_pos + (Math.Abs(rows) < 1 ? Math.Sign(rows) : rows))); return; }
        _to = Math.Clamp(_to + rows, 0, MaxFirst); Start();
    }

    /// <summary>Место для полосы прокрутки: сколько бы событий ни пришло, рисуется один раз за кадр.</summary>
    public void DragTo(double pos) { _to = Math.Clamp(pos, 0, MaxFirst); _jump = true; Start(); }

    void Start()
    {
        _asked = Stopwatch.GetTimestamp(); if (Moving) return;
        Moving = true; _last = _asked; CompositionTarget.Rendering += Tick;
    }
    void Stop() { if (!Moving) return; Moving = _jump = false; CompositionTarget.Rendering -= Tick; }

    void Tick(object? s, object e)
    {
        long now = Stopwatch.GetTimestamp(); double ms = Math.Min(50, Stopwatch.GetElapsedTime(_last, now).TotalMilliseconds); _last = now;
        if (_jump) { _pos = _to; _jump = false; } else _pos += (_to - _pos) * (1 - Math.Exp(-ms / 50));
        if (Stopwatch.GetElapsedTime(_asked, now).TotalMilliseconds > 90) _to = Math.Round(_to); // останавливаемся ровно на строке
        if (Math.Abs(_to - _pos) * RowHeight < 0.4)
        {
            _pos = _to;
            if (_to == Math.Round(_to)) { Stop(); Refresh(); Scrolled?.Invoke(); return; }
        }
        Place(); Scrolled?.Invoke();
    }

    /// <summary>Заполняет все видимые элементы заново.</summary>
    public void Refresh() { Array.Fill(_shown, -1); Place(); }

    void Place()
    {
        if (_pool.Count == 0) return;
        int first = FirstRow, see = VisibleRows, rows = _pool.Count / Columns; double h = RowHeight, k = XamlRoot?.RasterizationScale ?? 1; bool between = _pos - first > 1e-6;
        for (int row = first; row < first + rows; row++)
            for (int c = 0; c < Columns; c++)
            {
                int slot = row % rows * Columns + c, ix = row * Columns + c; var e = _pool[slot];
                bool on = ix < Count && (between || row < first + see);
                if (on && _shown[slot] != ix) { _shown[slot] = ix; Fill?.Invoke(e, ix); }
                float y = on ? (float)(Math.Round((see - 1 - (row - _pos)) * h * k) / k) : -20000; // по точкам экрана, иначе текст размоется
                if (e.Translation.Y != y) e.Translation = new Vector3(0, y, 0);
            }
    }

    /// <summary>Обходит заполненные элементы: обновить один дешевле, чем весь список.</summary>
    public void Each(Action<FrameworkElement, int> a) { for (int i = 0; i < _pool.Count; i++) if (_shown[i] >= 0 && _shown[i] < Count) a(_pool[i], _shown[i]); }

    public void Reveal(int index)
    {
        int row = index / Columns;
        if (row < _pos) Update(Count, row); else if (row >= FirstRow + VisibleRows) Update(Count, row - VisibleRows + 1); else Refresh();
    }

    public int IndexAt(Point p)
    {
        int c = Columns - 1 - Math.Clamp((int)(p.X / (ActualWidth / Columns)), 0, Columns - 1), i = ((int)Math.Ceiling(VisibleRows + _pos - p.Y / RowHeight) - 1) * Columns + c;
        return p.Y >= 0 && p.Y < VisibleRows * RowHeight && i >= 0 && i < Count ? i : -1;
    }

    protected override Size MeasureOverride(Size s)
    {
        double w = double.IsInfinity(s.Width) ? 400 : s.Width;
        foreach (var c in _pool) c.Measure(new Size(w / Columns, RowHeight));
        return new Size(w, double.IsInfinity(s.Height) ? 400 : s.Height);
    }

    protected override Size ArrangeOverride(Size s)
    {
        for (int i = 0; i < _pool.Count; i++) _pool[i].Arrange(new Rect((Columns - 1 - i % Columns) * (s.Width / Columns), 0, s.Width / Columns, RowHeight));
        return s;
    }
}
