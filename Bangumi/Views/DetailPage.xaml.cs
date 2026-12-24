using Bangumi.Common;
using Bangumi.Api;
using Bangumi.Api.Models;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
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
        public ObservableCollection<SubjectRelation> RelatedPreview { get; } = new ObservableCollection<SubjectRelation>();
        private int _relationsGeneration;

        public DetailPage()
        {
            this.InitializeComponent();
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(DetailPage), () => LoadPageAsync(e.Parameter));
        }

        private async Task LoadPageAsync(object parameter)
        {
            if (MainPage.RootPage?.IsRightContentFrame(Frame) != true)
                MainPage.RootPage?.SelectPlaceholderItem("详情");
            ViewModel = parameter as DetailViewModel;
            ViewModel?.ResumeLoads?.Invoke();
            if (ViewModel != null) ViewModel.PropertyChanged += Detail_PropertyChanged;
            var generation = ++_relationsGeneration;
            RelatedPreview.Clear();
            var subjectId = ViewModel?.SubjectId;
            if (string.IsNullOrWhiteSpace(subjectId)) { RelationsStatusText.Text = "无法读取条目编号"; return; }
            RelationsStatusText.Text = "正在加载关联条目…";
            try
            {
                var items = await BangumiApi.BgmApi.SubjectRelations(subjectId);
                if (generation != _relationsGeneration) return;
                foreach (var item in items.Take(5)) RelatedPreview.Add(item);
                RelationsStatusText.Text = items.Count == 0 ? "暂无关联条目" : string.Empty;
            }
            catch (Exception ex)
            {
                if (generation != _relationsGeneration) return;
                RelationsStatusText.Text = "关联条目加载失败，可进入全部关联页面重试";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Relations] PREVIEW_FAILED type={ex.GetType().Name}");
            }
        }

        protected override void OnNavigatedFrom(NavigationEventArgs e)
        {
            _relationsGeneration++;
            if (ViewModel != null) ViewModel.PropertyChanged -= Detail_PropertyChanged;
            ViewModel?.CancelPendingLoads?.Invoke();
            base.OnNavigatedFrom(e);
        }

        private void Detail_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e) => Bindings.Update();

        private void RetrySection_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string section)
                ViewModel?.RetrySection?.Invoke(section);
        }

        private void RelatedSubject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is SubjectRelation subject && subject.Id > 0)
                MainPage.RootPage?.NavigateToEpisodePage(subject.Id.ToString(), Frame);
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
