using System.ComponentModel;
using System.Windows;
using Microsoft.Win32;
using Outfitter.App.ViewModels;
using Outfitter.App.Views;

namespace Outfitter.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _main = new();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _main;
        _main.AskForOutfit = target => new AddOutfitWindow(new(_main, target)) { Owner = this }.ShowDialog();
        _main.Enlarge = outfit => new OutfitWindow(outfit) { Owner = this }.Show();
        _main.AskForMo2 = folder =>
        {
            var dialog = new OpenFolderDialog { Title = "Choose the MO2 folder, with ModOrganizer.ini in it", InitialDirectory = folder };
            return dialog.ShowDialog(this) == true ? dialog.FolderName : null;
        };
        Loaded += async (_, _) => await _main.LoadAsync();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (_main.Pending.IsPending)
            e.Cancel = MessageBox.Show(this, "Some changes are not applied yet. Close and lose them?", "Outfitter", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes;
        base.OnClosing(e);
    }
}
