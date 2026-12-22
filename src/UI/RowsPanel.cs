using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Foundation;

namespace FastClip.UI;

/// <summary>
/// Список с постоянным числом элементов. ListView не подходит: после 2 097 152 точек высоты (≈47 тысяч строк) он обрезает строки.
/// Здесь прокрутка — это номер строки, поэтому миллион записей стоит столько же, сколько десять.
/// Список растёт снизу вверх: запись 0, самая свежая, в правом нижнем углу; FirstRow — номер нижней видимой строки.
/// </summary>
public sealed partial class RowsPanel : Panel
{
    double _wanted = 36;
    /// <summary>Не меньше заданной: строки делят высоту поровну, под последней не остаётся пустой полосы.</summary>
    public double RowHeight => ActualHeight < 1 ? _wanted : ActualHeight / VisibleRows;
    public int Columns { get; private set; } = 1;
    public int Count { get; private set; }
    public int FirstRow { get; private set; }
    public int VisibleRows => Math.Max(1, (int)(ActualHeight / _wanted));
    public int TotalRows => (Count + Columns - 1) / Columns;
    public int MaxFirst => Math.Max(0, TotalRows - VisibleRows);
    public Func<FrameworkElement>? Make;
    public Action<FrameworkElement, int>? Fill;
    public event Action? Scrolled;
    readonly List<FrameworkElement> _pool = []; // свои ссылки: приводить типы WinRT под NativeAOT лишний раз не нужно

    public RowsPanel() => SizeChanged += (_, _) => Rebuild();

    public void Setup(double rowHeight, int columns, Func<FrameworkElement> make) { _wanted = rowHeight; Columns = columns; Make = make; Children.Clear(); _pool.Clear(); FirstRow = 0; Rebuild(); }

    void Rebuild()
    {
        if (Make is null || ActualHeight < 1) return;
        int need = VisibleRows * Columns;
        while (_pool.Count < need) { var e = Make(); _pool.Add(e); Children.Add(e); }
        while (_pool.Count > need) { _pool.RemoveAt(_pool.Count - 1); Children.RemoveAt(Children.Count - 1); }
        InvalidateMeasure(); InvalidateArrange(); foreach (var e in _pool) e.InvalidateMeasure();
        Update(Count, FirstRow);
    }

    public void Update(int count, int top)
    {
        Count = count; FirstRow = Math.Clamp(top, 0, MaxFirst);
        Refresh();
        Scrolled?.Invoke();
    }

    public void Refresh()
    {
        for (int i = 0; i < _pool.Count; i++)
        {
            int ix = FirstRow * Columns + i;
            var e = _pool[i];
            e.Visibility = ix < Count ? Visibility.Visible : Visibility.Collapsed;
            if (ix < Count) Fill?.Invoke(e, ix);
        }
    }

    public void Reveal(int index)
    {
        int row = index / Columns;
        if (row < FirstRow) Update(Count, row); else if (row >= FirstRow + VisibleRows) Update(Count, row - VisibleRows + 1); else Refresh();
    }

    public int IndexAt(Point p)
    {
        int c = Columns - 1 - Math.Clamp((int)(p.X / (ActualWidth / Columns)), 0, Columns - 1), i = (FirstRow + VisibleRows - 1 - (int)(p.Y / RowHeight)) * Columns + c;
        return p.Y >= 0 && p.Y < VisibleRows * RowHeight && i < Count ? i : -1;
    }

    protected override Size MeasureOverride(Size s)
    {
        double w = double.IsInfinity(s.Width) ? 400 : s.Width;
        foreach (var c in _pool) c.Measure(new Size(w / Columns, RowHeight));
        return new Size(w, double.IsInfinity(s.Height) ? 400 : s.Height);
    }

    protected override Size ArrangeOverride(Size s)
    {
        for (int i = 0; i < _pool.Count; i++) _pool[i].Arrange(new Rect((Columns - 1 - i % Columns) * (s.Width / Columns), (VisibleRows - 1 - i / Columns) * RowHeight, s.Width / Columns, RowHeight));
        return s;
    }
}
