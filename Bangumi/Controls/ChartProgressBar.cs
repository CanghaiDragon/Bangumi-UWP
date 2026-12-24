using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Shapes;

namespace Bangumi.Controls
{
    public static class ChartProgressBar
    {
        public static readonly DependencyProperty IsEnabledProperty =
            DependencyProperty.RegisterAttached("IsEnabled", typeof(bool), typeof(ChartProgressBar),
                new PropertyMetadata(false, OnIsEnabledChanged));

        public static bool GetIsEnabled(DependencyObject element) => (bool)element.GetValue(IsEnabledProperty);

        public static void SetIsEnabled(DependencyObject element, bool value) => element.SetValue(IsEnabledProperty, value);

        private static void OnIsEnabledChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
        {
            if (element is ProgressBar progressBar)
            {
                progressBar.Loaded -= OnLoaded;
                if ((bool)args.NewValue)
                {
                    progressBar.Loaded += OnLoaded;
                    if (progressBar.IsLoaded)
                        ApplyCorners(progressBar);
                }
            }
        }

        private static void OnLoaded(object sender, RoutedEventArgs args)
        {
            ApplyCorners((ProgressBar)sender);
        }

        private static void ApplyCorners(ProgressBar progressBar)
        {
            progressBar.ApplyTemplate();
            var radius = (CornerRadius)Application.Current.Resources["BangumiChartCornerRadius"];
            ApplyCornersToParts(progressBar, radius);
        }

        private static void ApplyCornersToParts(DependencyObject parent, CornerRadius radius)
        {
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
            {
                var child = VisualTreeHelper.GetChild(parent, i);
                if (child is Border border && border.Name == "DeterminateRoot")
                    border.CornerRadius = radius;
                else if (child is Rectangle rectangle &&
                    (rectangle.Name == "ProgressBarTrack" || rectangle.Name == "ProgressBarIndicator" ||
                     rectangle.Name == "DeterminateProgressBarIndicator"))
                {
                    rectangle.RadiusX = radius.TopLeft;
                    rectangle.RadiusY = radius.TopLeft;
                }

                ApplyCornersToParts(child, radius);
            }
        }
    }
}
