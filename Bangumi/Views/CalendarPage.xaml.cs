using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.ViewModels;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace Bangumi.Views
{
    /// <summary>
    /// 可用于自身或导航至 Frame 内部的空白页。
    /// </summary>
    public sealed partial class CalendarPage : Page, IPageStatus
    {
        public CalendarViewModel ViewModel { get; } = new CalendarViewModel();
        private readonly ObservableCollection<RankingItem> _rankingPreview = new ObservableCollection<RankingItem>();
        private readonly ObservableCollection<TagIndexItem> _tagPreview = new ObservableCollection<TagIndexItem>();
        private bool _rankingPreviewLoading;
        private bool _rankingPreviewLoaded;
        private bool _tagPreviewLoading;
        private bool _tagPreviewLoaded;
        private bool _isFullCalendar;

        public bool IsLoading => ViewModel.IsLoading || _rankingPreviewLoading || _tagPreviewLoading;

        public async Task Refresh()
        {
            var calendar = Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(CalendarPage), ViewModel.PopulateCalendarAsync);
            var ranking = _isFullCalendar ? Task.CompletedTask : LoadRankingPreviewAsync();
            var tags = _isFullCalendar ? Task.CompletedTask : LoadTagPreviewAsync();
            await Task.WhenAll(calendar, ranking, tags);
        }

        public CalendarPage()
        {
            InitializeComponent();
            RankingPreviewList.ItemsSource = _rankingPreview;
            TagPreviewList.ItemsSource = _tagPreview;
            if ((Application.Current as App)?.UseModernControls == true)
            {
                MyGridView.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
                TodayGridView.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
                RankingPreviewList.ItemContainerStyle = (Style)Application.Current.Resources["ModernGridItemStyle"];
            }
        }

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            bool fullCalendar = e.Parameter is string mode && mode == "full";
            _isFullCalendar = fullCalendar;
            TodayPanel.Visibility = fullCalendar ? Visibility.Collapsed : Visibility.Visible;
            FullCalendarPanel.Visibility = fullCalendar ? Visibility.Visible : Visibility.Collapsed;
            ViewModel.UpdateTodayItems();
        }

        private Visibility TodayEmptyVisibility(int count, bool isLoading)
        {
            return count == 0 && !isLoading ? Visibility.Visible : Visibility.Collapsed;
        }

        private void FullCalendar_Click(object sender, RoutedEventArgs e)
        {
            MainPage.RootPage?.NavigateToSidePage(typeof(CalendarPage), "full");
        }

        private void Ranking_Click(object sender, RoutedEventArgs e)
        {
            MainPage.RootPage?.NavigateToSidePage(typeof(RankingPage));
        }

        private void Tags_Click(object sender, RoutedEventArgs e)
        {
            MainPage.RootPage?.NavigateToSidePage(typeof(TagIndexPage));
        }

        private void TagPreview_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.Tag is string name)
                MainPage.RootPage?.NavigateToSidePage(typeof(TagSubjectsPage),
                    new TagSubjectsPageArgs { Type = SubjectType.Anime, Tag = name });
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            var ranking = !_isFullCalendar && !_rankingPreviewLoaded ? LoadRankingPreviewAsync() : Task.CompletedTask;
            var tags = !_isFullCalendar && !_tagPreviewLoaded ? LoadTagPreviewAsync() : Task.CompletedTask;
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(CalendarPage), async () =>
            {
                if (!ViewModel.IsLoading)
                {
                    if (ViewModel.CalendarCollection.Count == 0)
                    {
                        ViewModel.PopulateCalendarFromCache();
                        await ViewModel.PopulateCalendarAsync();
                    }
                    else
                    {
                        ViewModel.PopulateCalendarFromCache();
                        if (ViewModel.CalendarCollection.Count == 0)
                            await ViewModel.PopulateCalendarAsync();
                    }
                }
            });
            await Task.WhenAll(ranking, tags);
        }

        private async Task LoadRankingPreviewAsync()
        {
            if (_rankingPreviewLoading) return;
            _rankingPreviewLoading = true;
            RankingPreviewStatus.Text = "正在加载排行榜…";
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                RankingPageData result = null;
                await Bangumi.Networking.PageLoadDeadline.RunAsync("RankingPreview", async () =>
                    result = await BangumiApi.BgmApi.Ranking(SubjectType.Anime, "trends", 1));
                if (result == null) throw new TimeoutException("排行榜加载超时。");
                _rankingPreview.Clear();
                foreach (var item in result.Items.Take(10)) _rankingPreview.Add(item);
                _rankingPreviewLoaded = true;
                RankingPreviewStatus.Text = _rankingPreview.Count == 0 ? "暂无排行榜条目" : string.Empty;
            }
            catch (Exception ex)
            {
                RankingPreviewStatus.Text = "排行榜加载失败，可刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Ranking.Preview] LOAD_FAILED type={ex.GetType().Name}");
            }
            finally
            {
                _rankingPreviewLoading = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void RankingPreviewItem_Click(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is RankingItem item)
                MainPage.RootPage?.NavigateToEpisodePage(item.Id, Frame);
        }

        private async Task LoadTagPreviewAsync()
        {
            if (_tagPreviewLoading) return;
            _tagPreviewLoading = true;
            TagPreviewStatus.Text = "正在加载标签…";
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                TagIndexPageData result = null;
                await Bangumi.Networking.PageLoadDeadline.RunAsync("TagPreview", async () =>
                    result = await BangumiApi.BgmApi.TagIndex(SubjectType.Anime, 1));
                if (result == null) throw new TimeoutException("标签加载超时。");
                _tagPreview.Clear();
                foreach (var item in result.Items.Take(10)) _tagPreview.Add(item);
                _tagPreviewLoaded = true;
                TagPreviewStatus.Text = _tagPreview.Count == 0 ? "暂无标签" : string.Empty;
            }
            catch (Exception ex)
            {
                TagPreviewStatus.Text = "标签加载失败，可刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Tags.Preview] LOAD_FAILED type={ex.GetType().Name}");
            }
            finally
            {
                _tagPreviewLoading = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void GridView_ItemClick(object sender, ItemClickEventArgs e)
        {
            var selectedItem = (SubjectForCalendar)e.ClickedItem;
            MainPage.RootPage?.NavigateToEpisodePage(selectedItem.Id, Frame);
        }

    }
}
