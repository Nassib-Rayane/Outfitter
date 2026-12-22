using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Outfitter.Core.World;

namespace Outfitter.App.Views;

/// <summary>The name of a mod, which opens its page when MO2 knows it.</summary>
public sealed class ModLink : TextBlock
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(ModSource), typeof(ModLink), new(null, (d, _) => ((ModLink)d).Write()));
    public static readonly DependencyProperty BeforeProperty = DependencyProperty.Register(nameof(Before), typeof(string), typeof(ModLink), new("", (d, _) => ((ModLink)d).Write()));

    public ModSource? Source { get => (ModSource?)GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    /// <summary>Text in front of the name.</summary>
    public string Before { get => (string)GetValue(BeforeProperty); set => SetValue(BeforeProperty, value); }

    public ModLink() => TextWrapping = TextWrapping.Wrap;

    private void Write()
    {
        Inlines.Clear();
        Visibility = Source is null ? Visibility.Collapsed : Visibility.Visible;
        if (Source is not { } source) return;
        if (!string.IsNullOrEmpty(Before)) Inlines.Add(new Run(Before + " "));
        if (source.Page is { } page)
        {
            var link = new Hyperlink(new Run(source.Name)) { NavigateUri = page, ToolTip = page.AbsoluteUri };
            link.Click += (_, _) => Open(page);
            Inlines.Add(link);
        }
        else Inlines.Add(new Run(source.Name));
        if (source.Through is { } through) Inlines.Add(new Run($" (through {through})"));
    }

    private static void Open(Uri page)
    {
        try
        {
            Process.Start(new ProcessStartInfo(page.AbsoluteUri) { UseShellExecute = true })?.Dispose();
        }
        catch (Win32Exception)
        {
            MessageBox.Show($"No browser could open {page}.", "Outfitter", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
