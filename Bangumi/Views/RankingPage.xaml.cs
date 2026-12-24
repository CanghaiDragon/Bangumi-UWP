using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Networking;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Bangumi.Views
{
    public sealed partial class RankingPage : Page, IPageStatus
    {
        public sealed class FilterOption
        {
            public string Label { get; set; }
            public string Value { get; set; }
        }

        private readonly ObservableCollection<RankingItem> _items = new ObservableCollection<RankingItem>();
        private bool _ready;
        private bool _hasMore;
        private int _page = 1;
        public bool IsLoading { get; private set; }

        public RankingPage()
        {
            InitializeComponent();
            ResultsList.ItemsSource = _items;
            TypeFilter.DisplayMemberPath = "Label";
            TypeFilter.ItemsSource = Options("动画:2", "书籍:1", "游戏:4", "音乐:3", "三次元:6");
            SortFilter.DisplayMemberPath = "Label";
            SortFilter.ItemsSource = Options("热度:trends", "排名:rank");
            MonthFilter.DisplayMemberPath = "Label";
            var months = new List<FilterOption> { new FilterOption { Label = "全部月份", Value = "" } };
            for (int i = 1; i <= 12; i++) months.Add(new FilterOption { Label = i + " 月", Value = i.ToString() });
            MonthFilter.ItemsSource = months;
            MonthFilter.SelectedIndex = 0;
            SortFilter.SelectedIndex = 0;
            TypeFilter.SelectedIndex = 0;
            UpdateCategories();
            _ready = true;
            Loaded += RankingPage_Loaded;
        }

        private static List<FilterOption> Options(params string[] items)
        {
            var result = new List<FilterOption>();
            foreach (var item in items)
            {
                var parts = item.Split(':');
                result.Add(new FilterOption { Label = parts[0], Value = parts.Length > 1 ? parts[1] : "" });
            }
            return result;
        }

        private void UpdateCategories()
        {
            var type = (TypeFilter.SelectedItem as FilterOption)?.Value;
            CategoryFilter.DisplayMemberPath = "Label";
            CategoryFilter.ItemsSource = type == "2" ? Options("全部:", "TV:tv", "WEB:web", "OVA:ova", "剧场版:movie", "动态漫画:anime_comic", "其他:misc")
                : type == "1" ? Options("全部:", "漫画:comic", "小说:novel", "绘本:picture", "公式书:official", "写真:photo", "其他:misc")
                : type == "4" ? Options("全部:", "游戏:games", "扩展包:dlc", "软件:software", "桌游:tabletop")
                : type == "6" ? Options("全部:", "日剧:jp", "欧美剧:en", "华语剧:cn", "电视剧:tv", "电影:movie", "演出:live", "综艺:show", "其他:misc")
                : Options("全部:");
            CategoryFilter.SelectedIndex = 0;
        }

        private async void RankingPage_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= RankingPage_Loaded;
            await LoadAsync(1);
        }

        public Task Refresh() => LoadAsync(1);

        private async Task LoadAsync(int page)
        {
            if (IsLoading || !_ready) return;
            var yearText = YearFilter.Text.Trim();
            int? year = null;
            if (yearText.Length > 0)
            {
                if (!int.TryParse(yearText, out var parsedYear) || parsedYear < 1900 || parsedYear > 2100)
                {
                    StatusText.Text = "请输入 1900 至 2100 的年份。";
                    return;
                }
                year = parsedYear;
            }
            var monthValue = (MonthFilter.SelectedItem as FilterOption)?.Value;
            int? month = int.TryParse(monthValue, out var parsedMonth) ? parsedMonth : (int?)null;
            if (month.HasValue && !year.HasValue)
            {
                StatusText.Text = "选择月份前请先输入年份。";
                return;
            }
            var type = (SubjectType)int.Parse(((FilterOption)TypeFilter.SelectedItem).Value);
            var sort = ((FilterOption)SortFilter.SelectedItem).Value;
            var category = ((FilterOption)CategoryFilter.SelectedItem).Value;
            if (page == 1)
            {
                _items.Clear();
                _page = 1;
                _hasMore = false;
            }
            IsLoading = true;
            SetFiltersEnabled(false);
            PreviousButton.IsEnabled = NextButton.IsEnabled = false;
            LoadingRing.IsActive = true;
            StatusText.Text = string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                RankingPageData data = null;
                await PageLoadDeadline.RunAsync(nameof(RankingPage), async () =>
                    data = await BangumiApi.BgmApi.Ranking(type, sort, page, category, year, month));
                if (data == null) throw new InvalidOperationException("排行榜请求未完成。");
                _items.Clear();
                foreach (var item in data.Items) _items.Add(item);
                _page = page;
                _hasMore = data.HasMore;
                StatusText.Text = _items.Count == 0 ? "没有符合条件的条目" : string.Empty;
            }
            catch (Exception ex)
            {
                StatusText.Text = "排行榜加载失败，请刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Ranking.Load] FAILED type={ex.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
                SetFiltersEnabled(true);
                LoadingRing.IsActive = false;
                PreviousButton.IsEnabled = _page > 1;
                NextButton.IsEnabled = _hasMore;
                PageText.Text = "第 " + _page + " 页";
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private void SetFiltersEnabled(bool enabled)
        {
            TypeFilter.IsEnabled = enabled;
            SortFilter.IsEnabled = enabled;
            CategoryFilter.IsEnabled = enabled;
            YearFilter.IsEnabled = enabled;
            MonthFilter.IsEnabled = enabled;
            ApplyFilterButton.IsEnabled = enabled;
            ClearFilterButton.IsEnabled = enabled;
        }

        private async void TypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (!_ready) return;
            _ready = false;
            UpdateCategories();
            _ready = true;
            await LoadAsync(1);
        }
        private async void Filter_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_ready) await LoadAsync(1); }
        private async void ApplyFilter_Click(object sender, RoutedEventArgs e) => await LoadAsync(1);
        private async void ClearFilter_Click(object sender, RoutedEventArgs e)
        {
            if (IsLoading) return;
            _ready = false;
            TypeFilter.SelectedIndex = 0;
            SortFilter.SelectedIndex = 0;
            UpdateCategories();
            YearFilter.Text = string.Empty;
            MonthFilter.SelectedIndex = 0;
            _ready = true;
            await LoadAsync(1);
        }
        private async void Previous_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page - 1);
        private async void Next_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page + 1);
        private void ResultsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is RankingItem item) MainPage.RootPage?.NavigateToEpisodePage(item.Id, Frame);
        }
    }
}
