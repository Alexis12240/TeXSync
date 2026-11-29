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
        var navy = Color.FromArgb(255, 13, 20, 36);
        var veilOffset = new TranslateTransform();
        var veil = new Grid
        {
            Background = new SolidColorBrush(navy), RenderTransform = veilOffset, IsHitTestVisible = false,
        };
        var edge = LauncherRevealEdge(navy);
        edge.Height = edgeHeight;
        edge.VerticalAlignment = VerticalAlignment.Bottom;
        // Keep the opaque top of the gradient under the veil through DPI rounding.
        edge.RenderTransform = new TranslateTransform { Y = edgeHeight - 3 };
        veil.Children.Add(edge);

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

        Storyboard? reveal = null;
        frame.Loaded += (_, _) =>
        {
            reveal = new Storyboard();
            AddLauncherAnimation(reveal, brandOffset, "Y", 12, 0, 0, 380);
            var brandReveal = new DoubleAnimationUsingKeyFrames();
            foreach (var (millis, opacity) in new[] { (0, 0d), (380, 1d), (990, 1d), (1450, 0d) })
            {
                brandReveal.KeyFrames.Add(new EasingDoubleKeyFrame
                {
                    KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(millis)), Value = opacity,
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                });
            }
            Storyboard.SetTarget(brandReveal, brand);
            Storyboard.SetTargetProperty(brandReveal, "Opacity");
            reveal.Children.Add(brandReveal);
            AddLauncherAnimation(reveal, veilOffset, "Y", 0, -(frame.ActualHeight + edgeHeight), 1080, 1370);
            reveal.Completed += (_, _) =>
            {
                edge.RemoveFromVisualTree();
                frame.Children.Remove(veil);
                frame.Children.Remove(brand);
                content.IsHitTestVisible = true;
            };
            reveal.Begin();
        };
        frame.Unloaded += (_, _) =>
        {
            reveal?.Stop();
            if (frame.Children.Contains(veil))
            {
                edge.RemoveFromVisualTree();
            }
        };
    }

    private static CanvasControl LauncherRevealEdge(Color navy)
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

        var edge = new CanvasControl { IsHitTestVisible = false };
        edge.Draw += (sender, args) =>
        {
            using var bitmap = CanvasBitmap.CreateFromColors(sender, pixels, width, height, 96, CanvasAlphaMode.Premultiplied);
            args.DrawingSession.DrawImage(bitmap, new Rect(0, 0, sender.ActualWidth, sender.ActualHeight),
                new Rect(0, 0, width, height));
        };
        return edge;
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
