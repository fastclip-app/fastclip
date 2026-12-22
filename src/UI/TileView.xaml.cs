using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace FastClip.UI;

public sealed partial class TileView : UserControl
{
    public TileView() => InitializeComponent();
    public void Fill(ClipRow? r, Brush? edge, ImageSource? thumb, string number)
    {
        Frame.BorderBrush = edge; Pic.Source = thumb;
        Note.Text = number.Length > 0 ? number : r is null ? "" : $"{r.Width}×{r.Height}";
        Star.Visibility = r is { Pinned: true } ? Visibility.Visible : Visibility.Collapsed;
    }
}
