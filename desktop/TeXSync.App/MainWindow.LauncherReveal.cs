using System.Diagnostics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.UI.Xaml;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private Grid LauncherBackdrop()
    {
        var background = new Grid { Background = chrome, IsHitTestVisible = false };
        var glow = new RadialGradientBrush { Center = new Point(.5, .5), GradientOrigin = new Point(.5, .5),
            RadiusX = .5, RadiusY = .5 };
        var center = new GradientStop();
        var rim = new GradientStop { Offset = 1 };
        glow.GradientStops.Add(center);
        glow.GradientStops.Add(rim);
        SetGlowColors();
        background.ActualThemeChanged += (_, _) => SetGlowColors();

        void SetGlowColors()
        {
            center.Color = darkTheme ? Color.FromArgb(156, 54, 95, 172) : Color.FromArgb(142, 158, 194, 251);
            rim.Color = darkTheme ? Color.FromArgb(0, 54, 95, 172) : Color.FromArgb(0, 158, 194, 251);
        }
        var driftOffset = new TranslateTransform { X = -90, Y = 90 };
        var halo = new Border { Background = glow, RenderTransform = driftOffset };
        background.Children.Add(halo);
        background.SizeChanged += (_, args) => background.Clip = new RectangleGeometry
        {
            Rect = new Rect(0, 0, args.NewSize.Width, args.NewSize.Height),
        };
        if (new UISettings().AnimationsEnabled)
        {
            var drift = new Storyboard { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            AddLauncherAnimation(drift, driftOffset, "X", -90, 260, 0, 6800);
            AddLauncherAnimation(drift, driftOffset, "Y", 120, -175, 0, 6800);
            background.Loaded += (_, _) => drift.Begin();
            background.Unloaded += (_, _) => drift.Stop();
        }
        return background;
    }

    private void RevealLauncher(Grid frame, FrameworkElement content)
    {
        if (!new UISettings().AnimationsEnabled)
        {
            return;
        }

        const int edgeHeight = 288;
        const int hold = 1080;
        const int sweep = 1520;
        var navy = Color.FromArgb(255, 13, 20, 36);
        var veil = new Grid { Background = new SolidColorBrush(navy), IsHitTestVisible = false };
        var canvas = new CanvasControl { ClearColor = Microsoft.UI.Colors.Transparent, IsHitTestVisible = false };
        veil.Children.Add(canvas);

        var brand = new StackPanel
        {
            Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false, Opacity = 0,
        };
        brand.Children.Add(new Image
        {
            Source = new BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.png")), Width = 64, Height = 64,
        });
        brand.Children.Add(new TextBlock
        {
            Text = "TeXSync", FontFamily = new FontFamily("Georgia"), FontSize = 56,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), HorizontalAlignment = HorizontalAlignment.Center,
        });
        var brandOffset = new TranslateTransform { Y = 12 };
        brand.RenderTransform = brandOffset;
        AutomationProperties.SetAccessibilityView(brand, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);

        content.IsHitTestVisible = false;
        frame.Children.Add(veil);
        frame.Children.Add(brand);

        var clock = new Stopwatch();
        CanvasBitmap? edge = null;
        var progress = 0d;
        var started = false;
        var revealed = false;
        var released = false;

        canvas.CreateResources += (sender, _) =>
        {
            edge?.Dispose();
            edge = CreateLauncherRevealEdge(sender, navy);
        };
        canvas.Draw += (sender, args) =>
        {
            var width = sender.ActualWidth;
            var height = sender.ActualHeight;
            if (edge is null || width <= 0 || height <= 0)
            {
                return;
            }

            clock.Start();
            var elapsed = clock.Elapsed.TotalMilliseconds;
            var appear = SmoothStep(elapsed / 320);
            var fade = SmoothStep((elapsed - 985) / 440);
            brand.Opacity = appear * (1 - fade);
            brandOffset.Y = 12 * (1 - appear);

            if (elapsed >= hold && !started)
            {
                started = true;
                veil.Background = null;
            }

            // Keep the canvas in place and draw the edge relative to the viewport on every frame.
            progress = SmoothStep((elapsed - hold) / sweep);
            var join = height - (height + edgeHeight) * progress;
            if (join > 0)
            {
                args.DrawingSession.FillRectangle(0, 0, (float)width, (float)Math.Min(height, join + 2), navy);
            }
            if (progress < 1)
            {
                args.DrawingSession.DrawImage(edge, new Rect(0, join, width, edgeHeight), edge.Bounds);
            }
            revealed = progress >= 1;
        };
        frame.Loaded += (_, _) => CompositionTarget.Rendering += OnRendering;
        frame.Unloaded += (_, _) => ReleaseOverlay();

        void OnRendering(object? sender, object args)
        {
            if (revealed)
            {
                ReleaseOverlay();
                frame.Children.Remove(veil);
                frame.Children.Remove(brand);
                content.IsHitTestVisible = true;
            }
            else
            {
                canvas.Invalidate();
            }
        }

        void ReleaseOverlay()
        {
            if (released)
            {
                return;
            }
            released = true;
            CompositionTarget.Rendering -= OnRendering;
            canvas.RemoveFromVisualTree();
            edge?.Dispose();
            edge = null;
        }

        static double SmoothStep(double value)
        {
            value = Math.Clamp(value, 0, 1);
            return value * value * (3 - 2 * value);
        }
    }

    private static CanvasBitmap CreateLauncherRevealEdge(ICanvasResourceCreator device, Color navy)
    {
        const int width = 384;
        const int height = 192;
        var pixels = new Color[width * height];
        for (var x = 0; x < width; x++)
        {
            var across = (double)x / (width - 1);
            var curve = .045 + .30 * Math.Sin(Math.PI * across) + .08 * across;
            for (var y = 0; y < height; y++)
            {
                var distance = (double)y / (height - 1) - curve;
                var fade = Math.Clamp(distance / .52, 0, 1);
                var coverage = 1 - fade * fade * (3 - 2 * fade);
                var tint = Math.Sin(Math.PI * fade);
                pixels[y * width + x] = Color.FromArgb(
                    (byte)Math.Round(255 * coverage),
                    (byte)Math.Round((navy.R + 44 * tint) * coverage),
                    (byte)Math.Round((navy.G + 80 * tint) * coverage),
                    (byte)Math.Round((navy.B + 99 * tint) * coverage));
            }
        }

        return CanvasBitmap.CreateFromColors(device, pixels, width, height, 96, CanvasAlphaMode.Premultiplied);
    }

    private static void AddLauncherAnimation(Storyboard storyboard, DependencyObject target, string property,
        double from, double to, int delay, int duration)
    {
        var animation = new DoubleAnimation
        {
            From = from, To = to, BeginTime = TimeSpan.FromMilliseconds(delay),
            Duration = new Duration(TimeSpan.FromMilliseconds(duration)),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            EnableDependentAnimation = true,
        };
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        storyboard.Children.Add(animation);
    }
}
