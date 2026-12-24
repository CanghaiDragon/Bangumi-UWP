using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Networking;
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

namespace Bangumi.Views
{
    public sealed partial class TagIndexPage : Page, IPageStatus
    {
        private readonly ObservableCollection<TagIndexItem> _items = new ObservableCollection<TagIndexItem>();
        private bool _ready;
        private bool _hasMore;
        private int _page = 1;
        private string _appliedFilter = string.Empty;
        public bool IsLoading { get; private set; }

        public TagIndexPage()
        {
            InitializeComponent();
            TagsList.ItemsSource = _items;
            TypeFilter.SelectedIndex = 0;
            _ready = true;
            Loaded += Page_Loaded;
        }

        private async void Page_Loaded(object sender, RoutedEventArgs e)
        {
            Loaded -= Page_Loaded;
            await LoadAsync(1);
        }

        public Task Refresh() => LoadAsync(1);

        private async Task LoadAsync(int page)
        {
            if (!_ready || IsLoading || page < 1) return;
            var type = (SubjectType)int.Parse((string)((ComboBoxItem)TypeFilter.SelectedItem).Tag);
            var filter = page == 1 ? FilterText.Text.Trim() : _appliedFilter;
            if (page == 1) { _appliedFilter = filter; _items.Clear(); _page = 1; _hasMore = false; }
            IsLoading = true;
            TypeFilter.IsEnabled = FilterText.IsEnabled = SearchButton.IsEnabled = ClearButton.IsEnabled = false;
            PreviousButton.IsEnabled = NextButton.IsEnabled = false;
            LoadingRing.IsActive = true;
            StatusText.Text = string.Empty;
            MainPage.RootPage?.PageStatusChanged();
            try
            {
                TagIndexPageData data = null;
                await PageLoadDeadline.RunAsync(nameof(TagIndexPage), async () =>
                    data = await BangumiApi.BgmApi.TagIndex(type, page, filter));
                if (data == null) throw new TimeoutException("标签加载超时。");
                _items.Clear();
                foreach (var item in data.Items) _items.Add(item);
                _page = page;
                _hasMore = data.HasMore;
                StatusText.Text = _items.Count == 0 ? "没有符合条件的标签" : string.Empty;
            }
            catch (Exception ex)
            {
                StatusText.Text = "标签加载失败，请刷新重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Tags.Load] FAILED type={ex.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
                TypeFilter.IsEnabled = FilterText.IsEnabled = SearchButton.IsEnabled = ClearButton.IsEnabled = true;
                LoadingRing.IsActive = false;
                PreviousButton.IsEnabled = _page > 1;
                NextButton.IsEnabled = _hasMore;
                PageText.Text = "第 " + _page + " 页";
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        private async void TypeFilter_SelectionChanged(object sender, SelectionChangedEventArgs e) { if (_ready) await LoadAsync(1); }
        private async void Search_Click(object sender, RoutedEventArgs e) => await LoadAsync(1);
        private async void Clear_Click(object sender, RoutedEventArgs e) { FilterText.Text = string.Empty; await LoadAsync(1); }
        private async void Previous_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page - 1);
        private async void Next_Click(object sender, RoutedEventArgs e) => await LoadAsync(_page + 1);
        private void Tag_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is string name) || !(TypeFilter.SelectedItem is ComboBoxItem selected)) return;
            var type = (SubjectType)int.Parse((string)selected.Tag);
            var root = MainPage.RootPage;
            root?.NavigateToSidePage(typeof(TagSubjectsPage), new TagSubjectsPageArgs { Type = type, Tag = name },
                root.IsRightContentFrame(Frame));
        }
    }
}
