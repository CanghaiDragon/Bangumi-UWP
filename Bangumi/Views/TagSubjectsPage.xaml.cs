using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Networking;
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class TagSubjectsPageArgs
    {
        public SubjectType Type { get; set; }
        public string Tag { get; set; }
    }

    public sealed partial class TagSubjectsPage : Page, IPageStatus
    {
        private readonly ObservableCollection<RankingItem> _items = new ObservableCollection<RankingItem>();
        private TagSubjectsPageArgs _args;
        private bool _ready;
        private bool _hasMore;
        private int _page = 1;
        public bool IsLoading { get; private set; }

        public TagSubjectsPage()
        {
            InitializeComponent();
            SubjectsList.ItemsSource = _items;
            SortFilter.SelectedIndex = 0;
        }

        protected override async void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as TagSubjectsPageArgs;
            if (_args == null || string.IsNullOrWhiteSpace(_args.Tag))
            {
                StatusText.Text = "标签信息无效。";
                return;
            }
            TitleText.Text = _args.Tag;
            _ready = true;
            await LoadAsync(1);
        }

        public Task Refresh() => LoadAsync(1);

        private async Task LoadAsync(int page)
        {
            if (!_ready || IsLoading || _args == null || page < 1) return;
            var sort = (string)((ComboBoxItem)SortFilter.SelectedItem).Tag;
            if (page == 1) { _items.Clear(); _page = 1; _hasMore = false; }
            IsLoading = true;
            SortFilter.IsEnabled = PreviousButton.IsEnabled = NextButton.IsEnabled = false;
            LoadingRing.IsActive = true;
            StatusText.Text = string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                RankingPageData data = null;
                await PageLoadDeadline.RunAsync(nameof(TagSubjectsPage), async () =>
                    data = await BangumiApi.BgmApi.TagSubjects(_args.Type, _args.Tag, sort, page));
                if (data == null) throw new TimeoutException("标签条目加载超时。");
                _items.Clear();
                foreach (var item in data.Items) _items.Add(item);
                _page = page;
                _hasMore = data.HasMore;
                StatusText.Text = _items.Count == 0 ? "暂无条目" : string.Empty;
            }
            catch (Exception ex)
            {
                StatusText.Text = "标签条目加载失败，请刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[TagSubjects.Load] FAILED type={ex.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
                SortFilter.IsEnabled = true;
                PreviousButton.IsEnabled = _page > 1;
                NextButton.IsEnabled = _hasMore;
                PageText.Text = "第 " + _page + " 页";
                LoadingRing.IsActive = false;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private async void SortFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_ready) await LoadAsync(1); }
        private async void Previous_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page - 1);
        private async void Next_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page + 1);
        private void SubjectsList_ItemClick(object sender, ItemClickEventArgs e)
        {
            if (e.ClickedItem is RankingItem item) MainPage.RootPage?.NavigateToEpisodePage(item.Id, Frame);
        }
    }
}
