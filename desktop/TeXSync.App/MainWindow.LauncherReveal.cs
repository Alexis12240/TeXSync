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
        gradient.GradientStops.Add(new GradientStop { Color = selectedSurface.Color, Offset = .50 });
        gradient.GradientStops.Add(new GradientStop { Color = chrome.Color, Offset = 1 });
        var background = new Grid { Background = gradient, IsHitTestVisible = false };
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
        {
            var drift = new Storyboard { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever };
            var shift = new DoubleAnimation
            {
                From = .58, To = .28, Duration = new Duration(TimeSpan.FromSeconds(12)),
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
            Background = accent,
            IsHitTestVisible = false,
        };
        var brand = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 12,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        brand.Children.Add(new Image
        {
            Source = new Microsoft.UI.Xaml.Media.Imaging.BitmapImage(new Uri("ms-appx:///Assets/Square44x44Logo.png")),
            Width = 38,
            Height = 38,
            VerticalAlignment = VerticalAlignment.Center,
        });
        brand.Children.Add(new TextBlock
        {
            Text = "TeXSync",
            FontFamily = new FontFamily("Georgia"),
            FontSize = 40,
            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        });
        veil.Children.Add(brand);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(veil,
            Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        var lift = new TranslateTransform { Y = 28 };
        content.RenderTransform = lift;
        content.Opacity = 0;
        frame.Children.Add(veil);

        var reveal = new Storyboard();
        Animate(veil, "Opacity", 1, 0, 510, 460);
        Animate(content, "Opacity", 0, 1, 590, 470);
        Animate(lift, "Y", 28, 0, 590, 470);
        reveal.Completed += (_, _) =>
        {
            content.Opacity = 1;
            content.RenderTransform = null;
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
