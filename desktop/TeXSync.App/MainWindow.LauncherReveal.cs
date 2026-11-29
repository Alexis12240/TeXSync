using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace TeXSync.App;

public sealed partial class MainWindow
{
    private Grid LauncherBackdrop()
    {
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Windows.Foundation.Point(0, 0),
            EndPoint = new Windows.Foundation.Point(1, 1),
        };
        gradient.GradientStops.Add(new GradientStop { Color = chrome.Color, Offset = 0 });
        gradient.GradientStops.Add(new GradientStop { Color = darkTheme
            ? Windows.UI.Color.FromArgb(255, 29, 54, 66)
            : Windows.UI.Color.FromArgb(255, 211, 228, 244), Offset = .50 });
        gradient.GradientStops.Add(new GradientStop { Color = chrome.Color, Offset = 1 });
        var background = new Grid { Background = gradient, IsHitTestVisible = false };
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var drift = new Storyboard { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            var shift = new DoubleAnimation
            {
                From = .58, To = .15, Duration = new Duration(TimeSpan.FromSeconds(8)),
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(shift, gradient.GradientStops[1]);
            Storyboard.SetTargetProperty(shift, "Offset");
            drift.Children.Add(shift);
            background.Loaded += (_, _) => drift.Begin();
            background.Unloaded += (_, _) => drift.Stop();
        }
        return background;
    }

    private void RevealLauncher(Grid frame, FrameworkElement content)
    {
        if (!new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            return;
        }
        var veil = new Grid
        {
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 13, 24, 46)),
            IsHitTestVisible = false,
        };
        var brand = new StackPanel
        {
            Orientation = Orientation.Vertical,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brand.Children.Add(new Image
        {
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.png")),
            Width = 66,
            Height = 66,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        brand.Children.Add(new TextBlock
        {
            Text = "TeXSync",
            FontFamily = new FontFamily("Georgia"),
            FontSize = 56,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        veil.Children.Add(brand);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(veil,
            Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var lift = new TranslateTransform { Y = 40 };
        var brandLift = new TranslateTransform { Y = 12 };
        brand.RenderTransform = brandLift;
        brand.Opacity = 0;
        content.IsHitTestVisible = false;
        content.RenderTransform = lift;
        content.Opacity = 0;
        frame.Children.Add(veil);

        var reveal = new Storyboard();
        Animate(brand, "Opacity", 0, 1, 0, 420);
        Animate(brandLift, "Y", 12, 0, 0, 420);
        Animate(veil, "Opacity", 1, 0, 1470, 970);
        Animate(content, "Opacity", 0, 1, 1490, 1050);
        Animate(lift, "Y", 40, 0, 1490, 1050);
        reveal.Completed += (_, _) =>
        {
            content.Opacity = 1;
            content.RenderTransform = null;
            content.IsHitTestVisible = true;
            frame.Children.Remove(veil);
        };
        reveal.Begin();

        void Animate(DependencyObject target, string property, double from, double to, int delay, int duration)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to,
                BeginTime = TimeSpan.FromMilliseconds(delay),
                Duration = new Duration(TimeSpan.FromMilliseconds(duration)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                EnableDependentAnimation = true,
            };
            Storyboard.SetTarget(animation, target);
            Storyboard.SetTargetProperty(animation, property);
            reveal.Children.Add(animation);
        }
    }
}
