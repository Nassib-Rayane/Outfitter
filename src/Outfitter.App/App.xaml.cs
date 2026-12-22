using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Outfitter.Core.Analysis;

namespace Outfitter.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        if (OutsideMo2.Restarted()) Environment.Exit(0);

        // With the graphics card, WPF draws blank windows on some PCs; tables and text do not need it.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        // Bindings use en-US unless told otherwise; numbers should look like everywhere else on the PC.
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(XmlLanguage.GetLanguage(CultureInfo.CurrentCulture.IetfLanguageTag)));
        base.OnStartup(e);
    }
}

public abstract class OneWayConverter : IValueConverter
{
    public abstract object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture);
    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class StateNameConverter : OneWayConverter
{
    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DistributionState.NoEffect => "No effect",
        DistributionState.OtherLevel => "At another level",
        DistributionState.Optional => "Mod not installed",
        DistributionState.Off => "Switched off",
        _ => value?.ToString(),
    };
}

public sealed class StateBrushConverter : OneWayConverter
{
    private static readonly Brush Good = Frozen(0x2E, 0x9E, 0x5B), Weak = Frozen(0xD9, 0x8E, 0x04), Bad = Frozen(0xD6, 0x45, 0x45), Neutral = Frozen(0x8A, 0x8A, 0x8A);

    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        DistributionState.Works => Good,
        DistributionState.Weakened => Weak,
        DistributionState.Broken or DistributionState.NoEffect => Bad,
        _ => Neutral,
    };

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

/// <summary>"3.5 %"; a share too small to show is not called zero.</summary>
public sealed class PercentConverter : OneWayConverter
{
    public override object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        double p and > 0 and < 0.01 => "< " + 0.01.ToString("0.##", culture) + " %",
        double p => p.ToString("0.##", culture) + " %",
        _ => null,
    };
}

/// <summary>Visible for true, for a text and for a list with something in it.</summary>
public sealed class ShownConverter : OneWayConverter
{
    public override object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        bool shown = value switch
        {
            null => false,
            bool b => b,
            string s => s.Length > 0,
            System.Collections.ICollection c => c.Count > 0,
            _ => true,
        };
        return shown != (parameter as string == "not") ? Visibility.Visible : Visibility.Collapsed;
    }
}
