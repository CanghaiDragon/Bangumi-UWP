using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using Windows.UI.Xaml.Media;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class SubjectRelatedPageArgs
    {
        public string SubjectId { get; set; }
        public string Section { get; set; }
    }

    public sealed partial class SubjectRelatedPage : Page, IPageStatus
    {
        private readonly ObservableCollection<Blog> _reviews = new ObservableCollection<Blog>();
        private SubjectRelatedPageArgs _args;
        private int _reviewPage;
        private bool _hasMore;
        public bool IsLoading { get; private set; }

        public SubjectRelatedPage() => InitializeComponent();

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as SubjectRelatedPageArgs;
            if (_args == null || string.IsNullOrWhiteSpace(_args.SubjectId)) return;
            TitleText.Text = _args.Section == "relations" ? "全部关联" : _args.Section == "characters" ? "全部角色" : _args.Section == "staff" ? "全部演职人员" : "全部评论";
            RelationsList.Visibility = _args.Section == "relations" ? Visibility.Visible : Visibility.Collapsed;
            CharactersList.Visibility = _args.Section == "characters" ? Visibility.Visible : Visibility.Collapsed;
            StaffList.Visibility = _args.Section == "staff" ? Visibility.Visible : Visibility.Collapsed;
            ReviewsList.Visibility = _args.Section == "reviews" ? Visibility.Visible : Visibility.Collapsed;
            ReviewsList.ItemsSource = _reviews;
            await LoadAsync(true);
        }

        public Task Refresh() => LoadAsync(true);

        private async Task LoadAsync(bool refresh)
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(SubjectRelatedPage), () => LoadCoreAsync(refresh));
        }

        private async Task LoadCoreAsync(bool refresh)
        {
            if (IsLoading || _args == null) return;
            IsLoading = true;
            LoadingRing.IsActive = true;
            MoreButton.IsEnabled = false;
            StatusText.Text = string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                if (_args.Section == "relations")
                {
                    var items = await BangumiApi.BgmApi.SubjectRelations(_args.SubjectId);
                    RelationsList.ItemsSource = items;
                    StatusText.Text = items.Count == 0 ? "暂无关联条目" : string.Empty;
                }
                else if (_args.Section == "characters")
                {
                    var items = await BangumiApi.BgmApi.SubjectCharacters(_args.SubjectId);
                    CharactersList.ItemsSource = items;
                    StatusText.Text = items.Count == 0 ? "暂无角色资料" : string.Empty;
                }
                else if (_args.Section == "staff")
                {
                    var items = await BangumiApi.BgmApi.SubjectStaff(_args.SubjectId);
                    StaffList.ItemsSource = items;
                    StatusText.Text = items.Count == 0 ? "暂无演职资料" : string.Empty;
                }
                else if (_args.Section == "reviews")
                {
                    var nextPage = refresh ? 1 : _reviewPage + 1;
                    var items = await BangumiApi.BgmApi.SubjectReviews(_args.SubjectId, nextPage);
                    if (refresh) _reviews.Clear();
                    var added = 0;
                    foreach (var item in items)
                    {
                        if (_reviews.Any(existing => existing.Id == item.Id)) continue;
                        _reviews.Add(item);
                        added++;
                    }
                    _reviewPage = nextPage;
                    _hasMore = items.Count > 0 && added > 0;
                    MoreButton.Visibility = _hasMore ? Visibility.Visible : Visibility.Collapsed;
                    StatusText.Text = _reviews.Count == 0 ? "暂无评论" : string.Empty;
                }
            }
            catch (Exception ex)
            {
                StatusText.Text = "加载失败，请刷新重试";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Subject.Related] LOAD_FAILED section={_args.Section} type={ex.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
                LoadingRing.IsActive = false;
                MoreButton.IsEnabled = true;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private async void MoreButton_Click(object sender, RoutedEventArgs e) => await LoadAsync(false);

        private void RelatedSubject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is SubjectRelation subject && subject.Id > 0)
                MainPage.RootPage?.NavigateToEpisodePage(subject.Id.ToString(), Frame);
        }

        private void MonoItem_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is RelativePanel panel && panel.DataContext is int id && id > 0 && panel.Tag is string type)
                Frame.Navigate(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = id, IsCharacter = type == "character" });
        }

        private async void ItemsRepeater_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (sender is RelativePanel panel && Uri.TryCreate(panel.DataContext?.ToString(), UriKind.Absolute, out var uri) &&
                (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp))
                await Launcher.LaunchUriAsync(uri);
        }

        private void BlogItem_Tapped(object sender, TappedRoutedEventArgs e)
        {
            if (!(sender is RelativePanel panel) ||
                !Uri.TryCreate(panel.DataContext?.ToString(), UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase)) return;
            var match = System.Text.RegularExpressions.Regex.Match(uri.AbsolutePath, @"^/blog/(?<id>\d+)(?:/|$)");
            if (match.Success && int.TryParse(match.Groups["id"].Value, out var blogId))
                Frame.Navigate(typeof(BlogDetailPage), blogId);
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
                panel.Background = Resources["ListViewItemBackgroundPressed"] as SolidColorBrush;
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
