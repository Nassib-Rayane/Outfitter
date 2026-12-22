using System.Numerics;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Outfitter.View3D.Drawing;

namespace Outfitter.App.Views;

/// <summary>
/// Shows a scene drawn by the processor: drag to turn it, drag with the right button to move it,
/// wheel to zoom, double-click to start over. Coarser while it moves, smooth once it stops.
/// </summary>
public sealed class SceneView : FrameworkElement
{
    public static readonly DependencyProperty SceneProperty = DependencyProperty.Register(nameof(Scene), typeof(Scene), typeof(SceneView), new(null, (d, _) => ((SceneView)d).OnScene()));

    public Scene? Scene { get => (Scene?)GetValue(SceneProperty); set => SetValue(SceneProperty, value); }

    private readonly Renderer _renderer = new();
    private uint[] _large = [], _small = [];
    private WriteableBitmap? _picture;
    private Camera _camera;
    private Point _last;
    private bool _placed, _moving, _again, _drawing;

    public SceneView()
    {
        Focusable = true;
        ClipToBounds = true;
        Cursor = Cursors.SizeAll;
        SizeChanged += (_, _) =>
        {
            if (!_placed) Fit();
            Draw(moving: true);
        };
    }

    private void OnScene()
    {
        Fit();
        Draw(moving: false);
    }

    /// <summary>The whole scene, seen from the side it was already seen from.</summary>
    private void Fit()
    {
        _placed = false;
        if (Scene is { } scene && ActualHeight > 0) _camera = Camera.Whole(scene, (float)(ActualWidth / ActualHeight)) with { Turn = _camera.Turn };
    }

    /// <summary>Draws in the background; asked again meanwhile, only the last state counts.</summary>
    private async void Draw(bool moving)
    {
        (_moving, _again) = (moving, true);
        if (_drawing) return;
        _drawing = true;
        try
        {
            while (_again)
            {
                _again = false;
                var dpi = VisualTreeHelper.GetDpi(this);
                int width = (int)Math.Round(ActualWidth * dpi.DpiScaleX), height = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
                if (Scene is not { Parts.Count: > 0 } scene || width < 8 || height < 8)
                {
                    _picture = null;
                    InvalidateVisual();
                    continue;
                }
                var camera = _camera;
                bool fine = !_moving;
                var pixels = await Task.Run(() => Render(scene, camera, width, height, fine));
                if (_picture is null || _picture.PixelWidth != width || _picture.PixelHeight != height) _picture = new(width, height, dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32, null);
                _picture.WritePixels(new Int32Rect(0, 0, width, height), pixels, width * 4, 0);
                InvalidateVisual();
                if (fine || _again) continue;
                await Task.Delay(120);
                if (!_again) (_moving, _again) = (false, true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _picture = null;
            InvalidateVisual();
        }
        finally
        {
            _drawing = false;
        }
    }

    private uint[] Render(Scene scene, Camera camera, int width, int height, bool fine)
    {
        if (_small.Length != width * height) _small = new uint[width * height];
        if (!fine)
        {
            _renderer.Draw(scene, camera, width, height, _small);
            return _small;
        }
        if (_large.Length != width * height * 4) _large = new uint[width * height * 4];
        _renderer.Draw(scene, camera, width * 2, height * 2, _large);
        Renderer.Halve(_large, width * 2, height * 2, _small);
        return _small;
    }

    protected override void OnRender(DrawingContext to)
    {
        var all = new Rect(RenderSize);
        to.DrawRectangle(Brushes.Transparent, null, all);  // so that the mouse is felt everywhere
        if (_picture is not null) to.DrawImage(_picture, all);
        if (IsKeyboardFocused) to.DrawRectangle(null, new Pen(SystemColors.HighlightBrush, 1), all);
    }

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        Focus();
        if (e is { ChangedButton: MouseButton.Left, ClickCount: 2 })
        {
            _camera = _camera with { Turn = 0 };
            Fit();
            Draw(moving: false);
        }
        _last = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseUp(MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Released && e.RightButton == MouseButtonState.Released) ReleaseMouseCapture();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        if (!IsMouseCaptured) return;
        var now = e.GetPosition(this);
        var by = now - _last;
        _last = now;
        if (by.LengthSquared == 0) return;
        if (e.RightButton == MouseButtonState.Pressed) Shift(-(float)by.X, (float)by.Y, 1);
        else Turn((float)by.X * 0.01f, (float)by.Y * 0.01f);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var at = e.GetPosition(this);
        Zoom(MathF.Pow(0.9985f, e.Delta), (float)(at.X - ActualWidth / 2), (float)(ActualHeight / 2 - at.Y));
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Left: Turn(-0.2f, 0); break;
            case Key.Right: Turn(0.2f, 0); break;
            case Key.Up: Turn(0, 0.1f); break;
            case Key.Down: Turn(0, -0.1f); break;
            case Key.Add or Key.OemPlus: Zoom(0.85f, 0, 0); break;
            case Key.Subtract or Key.OemMinus: Zoom(1 / 0.85f, 0, 0); break;
            default: e.Handled = false; break;
        }
    }

    protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
    protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

    private void Turn(float around, float over)
    {
        _camera = _camera with { Turn = MathF.IEEERemainder(_camera.Turn + around, MathF.Tau), Tilt = Math.Clamp(_camera.Tilt + over, -1.4f, 1.4f) };
        Draw(moving: true);
    }

    /// <summary>Moves what is looked at, by a distance on the screen.</summary>
    private void Shift(float right, float up, float share)
    {
        float unit = _camera.Distance * Camera.Opening * 2 / (float)Math.Max(1, ActualHeight) * share;
        var axes = _camera.Axes();
        _camera = _camera with { Target = _camera.Target + axes.Right * (right * unit) + axes.Up * (up * unit) };
        _placed = true;
        Draw(moving: true);
    }

    /// <summary>What is under the mouse stays there.</summary>
    private void Zoom(float by, float right, float up)
    {
        float distance = Math.Clamp(_camera.Distance * by, 25, 3000);
        Shift(right, up, 1 - distance / _camera.Distance);
        _camera = _camera with { Distance = distance };
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
}
