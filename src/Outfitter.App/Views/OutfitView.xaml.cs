using System.Windows;
using System.Windows.Controls;

namespace Outfitter.App.Views;

public partial class OutfitView : UserControl
{
    public static readonly DependencyProperty PictureHeightProperty = DependencyProperty.Register(nameof(PictureHeight), typeof(double), typeof(OutfitView), new(400.0));

    public double PictureHeight { get => (double)GetValue(PictureHeightProperty); set => SetValue(PictureHeightProperty, value); }

    public OutfitView() => InitializeComponent();
}
