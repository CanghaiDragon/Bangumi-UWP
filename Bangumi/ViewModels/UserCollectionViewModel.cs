using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Controls;
using Bangumi.Helper;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;

namespace Bangumi.ViewModels
{
    /// <summary>
    /// 浏览其他用户公开收藏的独立状态，不读写当前用户的收藏缓存。
    /// </summary>
    public sealed class UserCollectionViewModel : ViewModelBase
    {
        private static readonly CollectionStatusType[] Statuses =
        {
            CollectionStatusType.Do,
            CollectionStatusType.Collect,
            CollectionStatusType.Wish,
            CollectionStatusType.OnHold,
            CollectionStatusType.Dropped
        };

        private User _user;
        private int _selectedIndex;
        private int _selectedPage;
        private int _loadGeneration;
        private CollectionStatusType? _selectedStatus;
        private int _detailTotal;
        private int _nextApiOffset;
        private bool _hasLoadedAllDetailItems;
        private readonly List<SubjectBaseE> _allDetailItems = new List<SubjectBaseE>();
        private readonly HashSet<int> _detailItemIds = new HashSet<int>();
        private string _searchText = string.Empty;
        private int _filterIndex;
        private int _sortIndex;
        private bool _isLoading;
        private bool _isUpdating;

        public User User
        {
            get => _user;
            private set
            {
                if (!Set(ref _user, value)) return;
                OnPropertyChanged(nameof(PageTitle));
            }
        }

        public string PageTitle => string.IsNullOrWhiteSpace(User?.NickName)
            ? $"{User?.UserName ?? User?.Id.ToString()}的收藏"
            : $"{User.NickName}的收藏";

        public ObservableCollection<Collection> SubjectCollection { get; } = new ObservableCollection<Collection>();
        public ObservableCollection<Collection> PagedSubjectCollection { get; } = new ObservableCollection<Collection>();
        public ObservableCollection<int> PageNumbers { get; } = new ObservableCollection<int>();
        public bool HasCollections => SubjectCollection.Any(group => group.Count > 0);

        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                if (!Set(ref _selectedIndex, Math.Max(0, Math.Min(4, value)))) return;
                _selectedStatus = null;
                IsDetailView = false;
                SelectedPage = 0;
                if (User != null) _ = LoadOverviewAsync();
            }
        }

        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (!Set(ref _isLoading, value)) return;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        public bool IsUpdating
        {
            get => _isUpdating;
            private set => Set(ref _isUpdating, value);
        }

        private bool _isDetailView;
        public bool IsDetailView
        {
            get => _isDetailView;
            private set
            {
                if (!Set(ref _isDetailView, value)) return;
                OnPropertyChanged(nameof(IsDetailToolbarVisible));
                OnPropertyChanged(nameof(PagerVisibility));
                OnPropertyChanged(nameof(GroupActionLabel));
                SelectedPage = 0;
                UpdatePageState();
            }
        }

        public bool IsDetailToolbarVisible => IsDetailView;
        public Visibility PagerVisibility => IsDetailView ? Visibility.Visible : Visibility.Collapsed;
        public string GroupActionLabel => IsDetailView ? "返回分类" : "查看全部";
        public int PageCount
        {
            get
            {
                var count = _hasLoadedAllDetailItems
                    ? GetFilteredSortedItems().Count
                    : _detailTotal;
                return IsDetailView ? Math.Max(1, (int)Math.Ceiling(count / 24.0)) : 1;
            }
        }
        public string PageLabel => $"第 {SelectedPage + 1} / {PageCount} 页";
        public bool HasPreviousPage => SelectedPage > 0;
        public bool HasNextPage => SelectedPage + 1 < PageCount;
        public bool HasMultiplePages => PageCount > 1;

        private int SelectedPage
        {
            get => _selectedPage;
            set
            {
                if (!Set(ref _selectedPage, value)) return;
                UpdatePageState();
            }
        }

        private SubjectType CurrentSubjectType => SelectedIndex switch
        {
            0 => SubjectType.Anime,
            1 => SubjectType.Book,
            2 => SubjectType.Music,
            3 => SubjectType.Game,
            4 => SubjectType.Real,
            _ => SubjectType.Anime
        };

        public async Task InitializeAsync(User user)
        {
            if (user == null || string.IsNullOrWhiteSpace(user.UserName))
                throw new ArgumentException("A valid Bangumi user is required.", nameof(user));
            User = user;
            await LoadOverviewAsync();
        }

        public async Task RefreshAsync()
        {
            await LoadOverviewAsync();
            if (IsDetailView) await LoadDetailPageAsync();
        }

        private async Task LoadOverviewAsync()
        {
            if (User == null || NetworkHelper.IsOffline) return;
            var generation = ++_loadGeneration;
            IsLoading = true;
            IsUpdating = true;
            try
            {
                var groups = new List<Collection>();
                foreach (var status in Statuses)
                {
                    var page = await BangumiApi.BgmApi.Collections(User.UserName, CurrentSubjectType, status, 0, 5);
                    if (generation != _loadGeneration) return;
                    page.Items = page.Items ?? new List<SubjectBaseE>();
                    page.Items.ForEach(item => item.ShowCollectionDetails = true);
                    groups.Add(page);
                }

                SubjectCollection.Clear();
                foreach (var group in groups) SubjectCollection.Add(group);
                OnPropertyChanged(nameof(HasCollections));
                UpdatePagedGroups();
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("获取该用户收藏失败！\n" + ex.Message, NotifyType.Error);
            }
            finally
            {
                if (generation == _loadGeneration)
                {
                    IsUpdating = false;
                    IsLoading = false;
                }
            }
        }

        public async Task ToggleGroupViewAsync(CollectionStatusType status)
        {
            if (IsDetailView)
            {
                ReturnToGroups();
                return;
            }
            var group = SubjectCollection.FirstOrDefault(item => item.Status.Id == status);
            if (group == null || User == null) return;

            _selectedStatus = status;
            _detailTotal = group.Count;
            _nextApiOffset = 0;
            _hasLoadedAllDetailItems = false;
            _allDetailItems.Clear();
            _detailItemIds.Clear();
            _searchText = string.Empty;
            _filterIndex = 0;
            _sortIndex = 0;
            SelectedPage = 0;
            IsDetailView = true;
            await LoadDetailPageAsync();
        }

        public void ReturnToGroups()
        {
            if (!IsDetailView) return;
            IsDetailView = false;
            _selectedStatus = null;
            UpdatePagedGroups();
        }

        public async Task ChangePageAsync(int delta) => await GoToPageAsync(SelectedPage + delta + 1);

        public async Task GoToPageAsync(int pageNumber)
        {
            if (!IsDetailView || IsUpdating || pageNumber < 1 || pageNumber > PageCount) return;
            SelectedPage = pageNumber - 1;
            if (_hasLoadedAllDetailItems) UpdateLocalPage();
            else await LoadDetailPageAsync();
        }

        public async Task ApplyDetailOptionsAsync(string searchText, int filterIndex, int sortIndex)
        {
            _searchText = searchText?.Trim() ?? string.Empty;
            _filterIndex = Math.Max(0, filterIndex);
            _sortIndex = Math.Max(0, sortIndex);
            if (!IsDetailView) return;

            if (!string.IsNullOrWhiteSpace(_searchText) || _filterIndex != 0 || _sortIndex != 0)
            {
                await EnsureAllItemsAsync();
                UpdateLocalPage();
            }
            else if (_hasLoadedAllDetailItems)
            {
                UpdateLocalPage();
            }
            else
            {
                SelectedPage = 0;
                await LoadDetailPageAsync();
            }
        }

        private async Task LoadDetailPageAsync()
        {
            if (!IsDetailView || !_selectedStatus.HasValue || User == null || NetworkHelper.IsOffline) return;
            IsLoading = true;
            IsUpdating = true;
            try
            {
                var page = await BangumiApi.BgmApi.Collections(User.UserName, CurrentSubjectType, _selectedStatus.Value, SelectedPage * 24, 24);
                _detailTotal = page.Count;
                _nextApiOffset = page.FetchedOffset + page.FetchedCount;
                _allDetailItems.Clear();
                _detailItemIds.Clear();
                AppendUnique(page.Items);
                page.ActionLabel = GroupActionLabel;
                page.CanOpenPageSelector = true;
                page.HeaderLabel = $"第 {SelectedPage + 1} 页";
                PagedSubjectCollection.Clear();
                PagedSubjectCollection.Add(page);
                UpdatePageState();
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("获取该用户收藏分页失败！\n" + ex.Message, NotifyType.Error);
            }
            finally
            {
                IsUpdating = false;
                IsLoading = false;
            }
        }

        private async Task EnsureAllItemsAsync()
        {
            if (_hasLoadedAllDetailItems || !_selectedStatus.HasValue || User == null || IsUpdating) return;
            IsLoading = true;
            IsUpdating = true;
            try
            {
                var nextOffset = 0;
                var total = _detailTotal;
                _allDetailItems.Clear();
                _detailItemIds.Clear();
                while (nextOffset < total)
                {
                    var page = await BangumiApi.BgmApi.Collections(User.UserName, CurrentSubjectType, _selectedStatus.Value, nextOffset, 50);
                    AppendUnique(page.Items);
                    total = Math.Max(total, page.Count);
                    var fetchedNextOffset = page.FetchedOffset + page.FetchedCount;
                    if (page.FetchedCount == 0 || fetchedNextOffset <= nextOffset) break;
                    nextOffset = fetchedNextOffset;
                }
                _nextApiOffset = nextOffset;
                _hasLoadedAllDetailItems = nextOffset >= total;
                _detailTotal = total;
                if (!_hasLoadedAllDetailItems)
                    NotificationHelper.Notify("收藏未能完整加载，筛选结果可能不完整。", NotifyType.Warn);
            }
            catch (Exception ex)
            {
                NotificationHelper.Notify("获取完整收藏列表失败！\n" + ex.Message, NotifyType.Error);
            }
            finally
            {
                IsUpdating = false;
                IsLoading = false;
            }
        }

        private void AppendUnique(IEnumerable<SubjectBaseE> items)
        {
            foreach (var item in items ?? Enumerable.Empty<SubjectBaseE>())
            {
                if (item != null && _detailItemIds.Add(item.SubjectId))
                {
                    item.ShowCollectionDetails = true;
                    _allDetailItems.Add(item);
                }
            }
        }

        private List<SubjectBaseE> GetFilteredSortedItems()
        {
            IEnumerable<SubjectBaseE> items = _allDetailItems;
            if (_filterIndex == 1) items = items.Where(item => item.CollectionRating > 0);
            else if (_filterIndex == 2) items = items.Where(item => !string.IsNullOrWhiteSpace(item.CollectionComment));
            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                var query = _searchText;
                items = items.Where(item =>
                    (item.Subject?.NameCn?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) ?? -1) >= 0 ||
                    (item.Subject?.Name?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) ?? -1) >= 0 ||
                    (item.CollectionComment?.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) ?? -1) >= 0 ||
                    (item.CollectionTags?.Any(tag => tag != null && tag.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0) ?? false));
            }
            return _sortIndex switch
            {
                1 => items.OrderByDescending(item => item.CollectionRating).ToList(),
                2 => items.OrderBy(item => item.Subject?.NameCn ?? item.Subject?.Name ?? string.Empty, StringComparer.CurrentCultureIgnoreCase).ToList(),
                _ => items.ToList()
            };
        }

        private void UpdateLocalPage()
        {
            var items = GetFilteredSortedItems();
            SelectedPage = Math.Min(SelectedPage, Math.Max(0, (int)Math.Ceiling(items.Count / 24.0) - 1));
            var status = _selectedStatus ?? CollectionStatusType.Do;
            PagedSubjectCollection.Clear();
            PagedSubjectCollection.Add(new Collection
            {
                Status = new CollectionStatus { Id = status, Name = status.GetDesc(CurrentSubjectType) },
                Count = items.Count,
                ActionLabel = GroupActionLabel,
                CanOpenPageSelector = true,
                HeaderLabel = $"第 {SelectedPage + 1} 页",
                Items = items.Skip(SelectedPage * 24).Take(24).ToList()
            });
            UpdatePageState();
        }

        private void UpdatePagedGroups()
        {
            PagedSubjectCollection.Clear();
            foreach (var group in SubjectCollection)
            {
                PagedSubjectCollection.Add(new Collection
                {
                    Status = group.Status,
                    Count = group.Count,
                    ActionLabel = GroupActionLabel,
                    Items = group.Items?.Take(5).ToList() ?? new List<SubjectBaseE>()
                });
            }
            UpdatePageState();
        }

        private void UpdatePageState()
        {
            var pageCount = PageCount;
            if (PageNumbers.Count != pageCount || !PageNumbers.SequenceEqual(Enumerable.Range(1, pageCount)))
            {
                PageNumbers.Clear();
                foreach (var number in Enumerable.Range(1, pageCount)) PageNumbers.Add(number);
            }
            OnPropertyChanged(nameof(PageCount));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(HasPreviousPage));
            OnPropertyChanged(nameof(HasNextPage));
            OnPropertyChanged(nameof(HasMultiplePages));
        }
    }
}
