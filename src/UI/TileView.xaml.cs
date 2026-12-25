using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FastClip.UI;

public sealed partial class TileView : UserControl
{
    long _id;
    public TileView(Action<long> near)
    {
        InitializeComponent();
        PointerEntered += (_, _) => Near.Visibility = _id != 0 ? Visibility.Visible : Visibility.Collapsed; PointerExited += (_, _) => Near.Visibility = Visibility.Collapsed;
        Near.Click += (_, _) => { if (_id != 0) near(_id); }; Near.DoubleTapped += (_, e) => e.Handled = true;
    }
    public void Picture(ImageSource? thumb) => Pic.Source = thumb;
    public void Fill(ClipRow? r, Brush? edge, ImageSource? thumb, string number)
    {
        _id = r?.Id ?? 0;
        Frame.BorderBrush = edge; Pic.Source = thumb;
        Note.Text = number.Length > 0 ? number : r is null ? "" : $"{r.Width}×{r.Height}";
        Star.Visibility = r is { Pinned: true } ? Visibility.Visible : Visibility.Collapsed;
    }
}
