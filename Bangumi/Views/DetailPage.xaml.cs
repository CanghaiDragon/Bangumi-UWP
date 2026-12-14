using Bangumi.Common;
using Bangumi.ViewModels;
using System;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class DetailPage : Page
    {
        public DetailViewModel ViewModel { get; private set; }

        public DetailPage()
        {
            this.InitializeComponent();
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("详情");
            ViewModel = e.Parameter as DetailViewModel;
        }

        private void ShowAllButton_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string section && !string.IsNullOrWhiteSpace(ViewModel?.SubjectId))
                Frame.Navigate(typeof(SubjectRelatedPage), new SubjectRelatedPageArgs { SubjectId = ViewModel.SubjectId, Section = section });
        }

        private void MonoItem_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is RelativePanel panel && panel.DataContext is int id && id > 0 && panel.Tag is string type)
                Frame.Navigate(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = id, IsCharacter = type == "character" });
        }

        private async void ItemsRepeater_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is RelativePanel panel)
            {
                // The URI to launch
                var uriWebPage = new Uri(panel.DataContext.ToString());

                // Launch the URI
                await Launcher.LaunchUriAsync(uriWebPage);
            }
        }

        private void BlogItem_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (!(sender is RelativePanel panel) ||
                !Uri.TryCreate(panel.DataContext?.ToString(), UriKind.Absolute, out var blogUri) ||
                !string.Equals(blogUri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase))
                return;

            var match = System.Text.RegularExpressions.Regex.Match(
                blogUri.AbsolutePath, @"^/blog/(?<id>\d+)(?:/|$)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (match.Success && int.TryParse(match.Groups["id"].Value, out var blogId))
                MainPage.RootPage?.NavigateToSidePage(typeof(BlogDetailPage), blogId, preserveBackStack: true);
        }

        private void RelativePanel_PointerEntered(object sender, PointerRoutedEventArgs e)
        {
            if (sender is RelativePanel panel)
            {
                panel.Background = Resources["ListViewItemBackgroundPointerOver"] as SolidColorBrush;
                Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Hand, 10);
            }
        }

        private void RelativePanel_PointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (sender is RelativePanel panel)
            {
                panel.Background = Resources["ListViewItemBackgroundPressed"] as SolidColorBrush;
                Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Hand, 10);
            }
        }

        private void RelativePanel_PointerExited(object sender, PointerRoutedEventArgs e)
        {
            if (sender is RelativePanel panel)
            {
                panel.Background = Converters.ConvertBrushFromString("Transparent");
                Window.Current.CoreWindow.PointerCursor = new Windows.UI.Core.CoreCursor(Windows.UI.Core.CoreCursorType.Arrow, 10);
            }
        }
    }
}
