using System.Windows;
using Outfitter.App.ViewModels;

namespace Outfitter.App.Views;

public partial class AddOutfitWindow : Window
{
    public AddOutfitWindow(AddOutfitViewModel model)
    {
        InitializeComponent();
        DataContext = model;
        model.Done += Close;
        Loaded += (_, _) => SearchBox.Focus();
    }
}
