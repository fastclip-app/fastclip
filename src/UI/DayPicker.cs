using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace FastClip.UI;

/// <summary>
/// Календарь истории: под каждым днём полоска, по которой видно, сколько записей; пустые дни погашены.
/// Щелчок по названию месяца открывает все месяцы года, колесо листает. Стрелки ходят по дням.
/// </summary>
public sealed partial class DayPicker
{
    readonly Func<string, Brush> _res; readonly Style _quiet; readonly DateTime _now; readonly Action<DateTime> _go;
    readonly Flyout _fly = new(); readonly Grid _body = new() { Width = 294, Height = 246 }; readonly TextBlock _title = new() { FontSize = 14.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold }, _say = new() { FontSize = 12, TextTrimming = TextTrimming.CharacterEllipsis };
    readonly Button _prev, _next; public readonly StackPanel Panel = new() { Spacing = 8, Width = 294, XYFocusKeyboardNavigation = XYFocusKeyboardNavigationMode.Enabled };
    Dictionary<DateTime, int>? _days; DateTime _month, _first = new(2000, 1, 1); bool _year; long _wheel;

    public DayPicker(Func<string, Brush> res, Style quiet, DateTime now, Action<DateTime> go)
    {
        _res = res; _quiet = quiet; _now = now; _go = go; _month = new(now.Year, now.Month, 1);
        _prev = Icon("\uE76B", "Раньше", () => Turn(-1)); _next = Icon("\uE76C", "Позже", () => Turn(1));
        var name = Plain(_title, () => { _year = !_year; Draw(); }); ToolTipService.SetToolTip(name, "Все месяцы");
        var head = new Grid(); foreach (var w in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) head.ColumnDefinitions.Add(new() { Width = w });
        Grid.SetColumn(name, 1); Grid.SetColumn(_next, 2); name.HorizontalAlignment = HorizontalAlignment.Center; head.Children.Add(_prev); head.Children.Add(name); head.Children.Add(_next);
        _say.Foreground = res("Ink2"); _title.Foreground = res("Ink");
        var quick = new Grid { ColumnSpacing = 4, RowSpacing = 4 }; for (int i = 0; i < 3; i++) quick.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) }); quick.RowDefinitions.Add(new()); quick.RowDefinitions.Add(new());
        var t = DateTime.Today; int k = 0;
        foreach (var (text, day) in new (string, Func<DateTime>)[] { ("Сегодня", () => t), ("Вчера", () => t.AddDays(-1)), ("Неделю назад", () => t.AddDays(-7)), ("Месяц назад", () => t.AddMonths(-1)), ("Год назад", () => t.AddYears(-1)), ("Самое начало", () => _first) })
        {
            var b = Plain(new TextBlock { Text = text, FontSize = 12, Foreground = res("Ink") }, () => Go(day())); b.Background = res("Chip"); b.Padding = new(4, 4, 4, 5); b.HorizontalAlignment = HorizontalAlignment.Stretch;
            Grid.SetColumn(b, k % 3); Grid.SetRow(b, k++ / 3); quick.Children.Add(b);
        }
        Panel.Children.Add(head); Panel.Children.Add(_body); Panel.Children.Add(_say); Panel.Children.Add(quick); Panel.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        Panel.PointerWheelChanged += (_, e) => { e.Handled = true; if (Environment.TickCount64 - _wheel < 90) return; _wheel = Environment.TickCount64; Turn(e.GetCurrentPoint(Panel).Properties.MouseWheelDelta > 0 ? -1 : 1); };
        Panel.PreviewKeyDown += (_, e) => { if (e.Key is Windows.System.VirtualKey.PageUp or Windows.System.VirtualKey.PageDown) { Turn(e.Key == Windows.System.VirtualKey.PageUp ? -1 : 1); e.Handled = true; } };
        _fly.Content = Panel; Draw();
    }

    public void ShowAt(FrameworkElement at) => _fly.ShowAt(at);
    public void Hide() => _fly.Hide();
    public void Days(Dictionary<DateTime, int> days) { _days = days; if (days.Count > 0) _first = days.Keys.Min(); Draw(); }

    void Go(DateTime d) { _fly.Hide(); _go(d < _first ? _first : d); }
    void Turn(int by) { var m = _year ? _month.AddYears(by) : _month.AddMonths(by); if (Can(m, by)) { _month = m; Draw(); } }
    bool Can(DateTime m, int by) => by < 0 ? (_year ? m.Year >= _first.Year : m.AddMonths(1) > _first) : _year ? m.Year <= DateTime.Today.Year : m <= DateTime.Today;

    Button Plain(object content, Action a) { var b = new Button { Style = _quiet, Content = content }; b.Click += (_, _) => a(); return b; }
    Button Icon(string glyph, string tip, Action a) { var b = Plain(new FontIcon { Glyph = glyph, FontSize = 12 }, a); b.Width = 36; b.Height = 30; b.Padding = new(0); ToolTipService.SetToolTip(b, tip); return b; }
    int Sum(DateTime a, DateTime b) => _days?.Where(d => d.Key >= a && d.Key < b).Sum(d => d.Value) ?? 0;
    void Say(string s) => _say.Text = s;

    void Draw()
    {
        _body.Children.Clear(); _body.RowDefinitions.Clear(); _body.ColumnDefinitions.Clear();
        _title.Text = _year ? _month.Year.ToString() : char.ToUpper(_month.ToString("MMMM yyyy", UI.Say.Ru)[0]) + _month.ToString("MMMM yyyy", UI.Say.Ru)[1..];
        _prev.IsEnabled = Can(_year ? _month.AddYears(-1) : _month.AddMonths(-1), -1); _next.IsEnabled = Can(_year ? _month.AddYears(1) : _month.AddMonths(1), 1);
        var from = _year ? new DateTime(_month.Year, 1, 1) : _month; string all = _days is null ? "" : UI.Say.Count(Sum(from, _year ? from.AddYears(1) : from.AddMonths(1)), "запись", "записи", "записей") + (_year ? " за год" : " за месяц"); Say(all);
        int cols = _year ? 3 : 7, rows = _year ? 4 : 7;
        for (int i = 0; i < cols; i++) _body.ColumnDefinitions.Add(new() { Width = new(1, GridUnitType.Star) });
        for (int i = 0; i < rows; i++) _body.RowDefinitions.Add(new() { Height = !_year && i == 0 ? new(22) : new(1, GridUnitType.Star) });
        void Put(FrameworkElement e, int col, int row) { Grid.SetColumn(e, col); Grid.SetRow(e, row); _body.Children.Add(e); }
        void Cell(string text, int count, int max, bool here, bool today, bool future, int col, int row, string about, Action a)
        {
            var g = new Grid(); bool some = _days is null ? !future : count > 0;
            g.Children.Add(new TextBlock { Text = text, FontSize = _year ? 13.5 : 13, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new(0, 0, 0, 3), Foreground = _res(some ? "Ink" : "Ink2"), Opacity = some ? 1 : 0.45 });
            if (count > 0) g.Children.Add(new Border { Height = 3, CornerRadius = new(1.5), Width = (_year ? 14 : 5) + (_year ? 40 : 19) * Math.Sqrt((double)count / max), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Background = _res("Mark") });
            if (!some) { g.Margin = new(1, 3, 1, 5); if (today) { g.BorderThickness = new(1); g.BorderBrush = _res("Mark"); g.CornerRadius = new(6); } g.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent); g.PointerEntered += (_, _) => Say(about); g.PointerExited += (_, _) => Say(all); Put(g, col, row); return; }
            var b = Plain(g, a); b.Padding = new(0, 2, 0, 4); b.Margin = new(1); b.HorizontalAlignment = HorizontalAlignment.Stretch; b.VerticalAlignment = VerticalAlignment.Stretch; b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.VerticalContentAlignment = VerticalAlignment.Stretch;
            if (here) b.Background = _res("Selected"); if (today) { b.BorderThickness = new(1); b.BorderBrush = _res("Mark"); }
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(b, about); b.PointerEntered += (_, _) => Say(about); b.PointerExited += (_, _) => Say(all); b.GotFocus += (_, _) => Say(about);
            Put(b, col, row); if (here) b.Loaded += (_, _) => b.Focus(FocusState.Programmatic);
        }
        string Of(int n) => _days is null ? "" : ": " + (n == 0 ? "записей нет" : UI.Say.Count(n, "запись", "записи", "записей"));
        if (_year)
        {
            int max = Math.Max(1, Enumerable.Range(0, 12).Max(m => Sum(from.AddMonths(m), from.AddMonths(m + 1))));
            for (int m = 0; m < 12; m++) { var at = from.AddMonths(m); int n = Sum(at, at.AddMonths(1)); string name = UI.Say.Ru.DateTimeFormat.MonthNames[m]; Cell(name, n, max, at.Year == _now.Year && at.Month == _now.Month, false, at > DateTime.Today, m % 3, m / 3, char.ToUpper(name[0]) + name[1..] + Of(n), () => { _month = at; _year = false; Draw(); }); }
            return;
        }
        string[] week = ["пн", "вт", "ср", "чт", "пт", "сб", "вс"];
        for (int i = 0; i < 7; i++) Put(new TextBlock { Text = week[i], FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center, Foreground = _res("Ink2") }, i, 0);
        int shift = ((int)_month.DayOfWeek + 6) % 7, len = DateTime.DaysInMonth(_month.Year, _month.Month), top = 1; for (int d = 0; d < len; d++) top = Math.Max(top, _days?.GetValueOrDefault(_month.AddDays(d)) ?? 0);
        for (int d = 0; d < len; d++) { var at = _month.AddDays(d); int n = _days?.GetValueOrDefault(at) ?? 0, cell = shift + d; Cell((d + 1).ToString(), n, top, at == _now, at == DateTime.Today, at > DateTime.Today, cell % 7, 1 + cell / 7, at.ToString("d MMMM, dddd", UI.Say.Ru) + Of(n), () => Go(at)); }
    }
}
