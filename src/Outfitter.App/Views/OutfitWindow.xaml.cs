using System.Windows;
using System.Windows.Input;
using Outfitter.App.ViewModels;

namespace Outfitter.App.Views;

/// <summary>An outfit as large as the user wants it.</summary>
public partial class OutfitWindow : Window
{
    public OutfitWindow(OutfitViewModel outfit)
    {
        InitializeComponent();
        DataContext = outfit;
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
        };
    }
}
