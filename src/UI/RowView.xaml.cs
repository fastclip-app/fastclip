using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;

namespace FastClip.UI;

public sealed partial class RowView : UserControl
{
    static SolidColorBrush C(byte a, uint rgb) => new(Windows.UI.Color.FromArgb(a, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
    static readonly (Brush ink, Brush tint)[] Colors = [.. new uint[] { 0x8A93A3, 0xA78BFA, 0x4C9AFF, 0x3FB98A, 0xE0A030 }.Select(c => ((Brush)C(255, c), (Brush)C(38, c)))];
    bool _over, _sel, _near; ClipRow? _row;

    public RowView(Action<long> near)
    {
        InitializeComponent();
        PointerEntered += (_, _) => { _over = true; Hover(); }; PointerExited += (_, _) => { _over = false; Hover(); };
        Near.Click += (_, _) => { if (_row is { } r) near(r.Id); }; Near.DoubleTapped += (_, e) => e.Handled = true; // двойной щелчок по строке вставляет
    }
    static Visibility V(bool b) => b ? Visibility.Visible : Visibility.Collapsed;
    void Hover() { Over.Visibility = V(_over && !_sel); Near.Visibility = V(_near && _row is not null && (_over || _sel)); }

    public void Picture(ImageSource? thumb) => Pic.Source = thumb;

    public void Fill(ClipRow? r, string when, string day, bool edge, Brush? selected, double strength, ImageSource? thumb, string number, Brush numberInk, bool near)
    {
        bool same = r is not null && ReferenceEquals(r, _row); _row = r; _near = near;
        Back.Background = selected; Back.Opacity = strength; Edge.Visibility = V(edge); Day.Text = day; Day.Visibility = V(day.Length > 0); _sel = selected is not null; Hover();
        Num.Text = number; Num.Foreground = numberInk; When.Text = when; Pic.Source = thumb;
        if (same) return; // содержимое то же: разбор и раскладка текста — самая дорогая часть строки
        bool image = r?.Kind == ClipKind.Image || r is { ImageBlob: not 0 };
        Box.Visibility = V(image); Tint.Visibility = V(!image && r is not null);
        Star.Visibility = V(r is { Pinned: true });
        if (r is null) { Body.Text = ""; return; }
        bool styled = (r.Flags & (ClipFlags.Html | ClipFlags.Rtf)) != 0;
        var (glyph, color) = r.Kind switch { ClipKind.Link => ("\uE71B", 2), ClipKind.Image => ("\uEB9F", 3), ClipKind.Files => ("\uE8B7", 4), _ => styled ? ("\uE8D2", 1) : ("\uE8A5", 0) };
        Glyph.Glyph = glyph; Glyph.Foreground = Colors[color].ink; Tint.Background = Colors[color].tint;
        if (r.Kind == ClipKind.Link && Uri.TryCreate(r.Preview, UriKind.Absolute, out var u) && u.Host.Length > 0)
        {
            Body.Inlines.Clear();
            Body.Inlines.Add(new Run { Text = u.Host.StartsWith("www.") ? u.Host[4..] : u.Host, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
            string rest = Cut(Uri.UnescapeDataString(u.PathAndQuery)); if (rest.Length > 1) Body.Inlines.Add(new Run { Text = "  " + rest });
        }
        else if (r.Kind == ClipKind.Image) Body.Text = Cut(r.Preview + (r.Title.Length > 0 ? "  " + r.Title : ""));
        else Body.Text = Cut((r.Kind == ClipKind.Files && r.Size > 1 ? Say.Count(r.Size, "файл", "файла", "файлов") + ": " : "") + r.Preview);
    }

    /// <summary>В строку помещается одна строчка: длинный хвост только тратит время на раскладку.</summary>
    static string Cut(string s) => s.Length > 400 ? s[..400] : s;
}

/// <summary>Русские числа и даты.</summary>
public static class Say
{
    public static readonly System.Globalization.CultureInfo Ru = new("ru-RU");
    public static string Plural(long n, string one, string few, string many) { long a = Math.Abs(n) % 100, b = a % 10; return a is > 10 and < 20 ? many : b == 1 ? one : b is > 1 and < 5 ? few : many; }
    public static string Count(long n, string one, string few, string many) => $"{n.ToString("N0", Ru)} {Plural(n, one, few, many)}";
    public static string When(DateTime t)
    {
        var d = DateTime.Today - t.Date;
        return d.Days == 0 ? "сегодня, " + t.ToString("HH:mm") : d.Days == 1 ? "вчера, " + t.ToString("HH:mm") : t.ToString(t.Year == DateTime.Today.Year ? "d MMMM, HH:mm" : "d MMMM yyyy, HH:mm", Ru);
    }
    /// <summary>Подпись дня: у сегодняшнего её нет, время говорит само за себя.</summary>
    public static string Day(DateTime t)
    {
        var d = (DateTime.Today - t.Date).Days;
        return d == 0 ? "" : d == 1 ? "вчера" : t.ToString("d MMM", Ru).TrimEnd('.') + (t.Year == DateTime.Today.Year ? "" : " " + t.Year);
    }
    public static string Bytes(long n) => n < 1 << 20 ? $"{n / 1024.0:N0} КБ" : n < 1 << 30 ? $"{n / 1048576.0:N0} МБ" : (n / 1073741824.0).ToString("N1", Ru) + " ГБ";
}
