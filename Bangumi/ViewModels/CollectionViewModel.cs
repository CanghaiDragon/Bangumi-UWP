using Bangumi.Api;
using Bangumi.Api.Common;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Controls;
using Bangumi.Helper;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;

namespace Bangumi.ViewModels
{
    public class CollectionViewModel : ViewModelBase
    {
        public CollectionViewModel()
        {
            IsLoading = false;
        }

        public ObservableCollection<Collection> SubjectCollection { get; set; } = new ObservableCollection<Collection>();

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                Set(ref _isLoading, value);
                MainPage.RootPage.PageStatusChanged();
            }
        }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            set
            {
                Set(ref _isUpdating, value);
            }
        }

        private int _selectedIndex;
        public int SelectedIndex
        {
            get => _selectedIndex;
            set
            {
                Set(ref _selectedIndex, value);
                _selectedStatus = null;
                IsDetailView = false;
                SelectedPage = 0;
                if (!BangumiApi.BgmOAuth.IsLogin)
                {
                    return;
                }
                PopulateSubjectCollectionFromCache();
                _ = PopulateSubjectCollectionAsync();
            }
        }

        private int _selectedPage;
        public int SelectedPage
        {
            get => _selectedPage;
            private set
            {
                if (!Set(ref _selectedPage, value)) return;
                NotifyPageStateChanged();
            }
        }

        private bool _isDetailView;
        public bool IsDetailView
        {
            get => _isDetailView;
            private set
            {
                if (!Set(ref _isDetailView, value)) return;
                OnPropertyChanged(nameof(GroupActionLabel));
                OnPropertyChanged(nameof(IsDetailToolbarVisible));
                OnPropertyChanged(nameof(PagerVisibility));
                _detailTotal = 0;
                SelectedPage = 0;
                UpdatePagedSubjectCollection();
            }
        }

        private CollectionStatusType? _selectedStatus;
        private int _detailTotal;
        private readonly List<SubjectBaseE> _allDetailItems = new List<SubjectBaseE>();
        private readonly HashSet<int> _detailItemIds = new HashSet<int>();
        private int _detailPageOffset;
        private int _detailNextApiOffset;
        private bool _hasLoadedAllDetailItems;
        private string _searchText = string.Empty;
        private int _filterIndex;
        private int _sortIndex;
        private bool HasActiveDetailOptions => !string.IsNullOrWhiteSpace(_searchText) || _filterIndex != 0 || _sortIndex != 0;
        public int PageCount
        {
            get
            {
                if (!IsDetailView) return 1;
                var count = _hasLoadedAllDetailItems
                    ? GetFilteredSortedItems().Count
                    : _detailTotal > 0
                        ? _detailTotal
                    : SubjectCollection.FirstOrDefault(group => group.Status.Id == _selectedStatus)?.Count ?? 0;
                return Math.Max(1, (int)Math.Ceiling(count / 24.0));
            }
        }
        public string PageLabel => $"第 {SelectedPage + 1} / {PageCount} 页";
        public bool IsDetailToolbarVisible => IsDetailView;
        public Visibility HasMultiplePages => PageCount > 1 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility PagerVisibility => IsDetailView ? Visibility.Visible : Visibility.Collapsed;
        public string GroupActionLabel => IsDetailView ? "返回分类" : "查看全部";
        public bool HasPreviousPage => SelectedPage > 0;
        public bool HasNextPage => SelectedPage + 1 < PageCount;
        public ObservableCollection<int> PageNumbers { get; } = new ObservableCollection<int>();
        public ObservableCollection<Collection> PagedSubjectCollection { get; } = new ObservableCollection<Collection>();

        public async Task ApplyDetailOptionsAsync(string searchText, int filterIndex, int sortIndex)
        {
            _searchText = searchText?.Trim() ?? string.Empty;
            _filterIndex = Math.Max(0, filterIndex);
            _sortIndex = Math.Max(0, sortIndex);
            if (!IsDetailView) return;

            if (HasActiveDetailOptions)
            {
                if (!_hasLoadedAllDetailItems && _detailPageOffset != 0)
                {
                    SelectedPage = 0;
                    await LoadDetailPageAsync();
                }
                await EnsureAllDetailItemsAsync();
                UpdateDetailPageFromLocal();
            }
            else
            {
                SelectedPage = 0;
                if (_hasLoadedAllDetailItems) UpdateDetailPageFromLocal();
                else await LoadDetailPageAsync();
            }
        }

        private async Task EnsureAllDetailItemsAsync()
        {
            if (_hasLoadedAllDetailItems || !_selectedStatus.HasValue || IsUpdating) return;
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }

            try
            {
                IsLoading = true;
                IsUpdating = true;
                var total = Math.Max(_detailTotal, SubjectCollection.FirstOrDefault(group => group.Status.Id == _selectedStatus)?.Count ?? 0);
                while (_detailNextApiOffset < total)
                {
                    var page = await BangumiApi.BgmApi.Collections(SubjectType, _selectedStatus.Value, _detailNextApiOffset, 50);
                    if (page.FetchedCount == 0) break;
                    AppendUniqueDetailItems(page.Items);
                    var nextOffset = page.FetchedOffset + page.FetchedCount;
                    if (nextOffset <= _detailNextApiOffset) break;
                    _detailNextApiOffset = nextOffset;
                    total = Math.Max(total, page.Count);
                }
                _hasLoadedAllDetailItems = _detailNextApiOffset >= total;
                if (!_hasLoadedAllDetailItems)
                    NotificationHelper.Notify("收藏列表未能完整加载，筛选结果可能不完整。", NotifyType.Warn);
            }
            catch (Exception e)
            {
                NotificationHelper.Notify("获取完整收藏列表失败！\n" + e.Message, NotifyType.Error);
            }
            finally
            {
                IsUpdating = false;
                IsLoading = false;
            }
        }

        private List<SubjectBaseE> GetFilteredSortedItems()
        {
            IEnumerable<SubjectBaseE> items = _allDetailItems.GroupBy(item => item.SubjectId).Select(group => group.First());
            if (_filterIndex == 1) items = items.Where(item => item.CollectionRating > 0);
            else if (_filterIndex == 2) items = items.Where(item => !string.IsNullOrWhiteSpace(item.CollectionComment));
            if (!string.IsNullOrWhiteSpace(_searchText))
            {
                var query = _searchText.Trim();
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

        private void UpdateDetailPageFromLocal()
        {
            var items = GetFilteredSortedItems();
            SelectedPage = Math.Min(SelectedPage, Math.Max(0, (int)Math.Ceiling(items.Count / 24.0) - 1));
            var group = SubjectCollection.FirstOrDefault(item => item.Status.Id == _selectedStatus);
            PagedSubjectCollection.Clear();
            PagedSubjectCollection.Add(new Collection
            {
                Status = group?.Status ?? new CollectionStatus { Id = _selectedStatus.Value, Name = _selectedStatus.Value.GetDesc(SubjectType) },
                Count = items.Count,
                ActionLabel = GroupActionLabel,
                CanOpenPageSelector = true,
                HeaderLabel = $"第 {SelectedPage + 1} 页",
                Items = items.Skip(SelectedPage * 24).Take(24).ToList()
            });
            NotifyPageStateChanged();
        }

        private void UpdatePagedSubjectCollection()
        {
            PagedSubjectCollection.Clear();
            if (!IsDetailView)
            {
                foreach (var group in SubjectCollection)
                {
                    PagedSubjectCollection.Add(new Collection
                    {
                        Status = group.Status,
                        Count = group.Count,
                        ActionLabel = GroupActionLabel,
                        Items = group.Items.Take(5).ToList()
                    });
                }
            }
            NotifyPageStateChanged();
        }

        private void NotifyPageStateChanged()
        {
            var pageCount = PageCount;
            if (PageNumbers.Count != pageCount || !PageNumbers.SequenceEqual(Enumerable.Range(1, pageCount)))
            {
                PageNumbers.Clear();
                foreach (var pageNumber in Enumerable.Range(1, pageCount)) PageNumbers.Add(pageNumber);
            }
            OnPropertyChanged(nameof(PageCount));
            OnPropertyChanged(nameof(PageLabel));
            OnPropertyChanged(nameof(HasMultiplePages));
            OnPropertyChanged(nameof(HasPreviousPage));
            OnPropertyChanged(nameof(HasNextPage));
        }

        public async Task ToggleGroupViewAsync(CollectionStatusType status)
        {
            if (IsDetailView)
            {
                ReturnToGroups();
                return;
            }

            if (!SubjectCollection.Any(group => group.Status.Id == status)) return;
            _selectedStatus = status;
            _detailTotal = SubjectCollection.First(group => group.Status.Id == status).Count;
            _allDetailItems.Clear();
            _detailItemIds.Clear();
            _detailPageOffset = 0;
            _detailNextApiOffset = 0;
            _hasLoadedAllDetailItems = false;
            IsDetailView = true;
            await LoadDetailPageAsync();
            if (HasActiveDetailOptions)
            {
                await EnsureAllDetailItemsAsync();
                UpdateDetailPageFromLocal();
            }
        }

        public void ReturnToGroups()
        {
            if (!IsDetailView) return;
            IsDetailView = false;
            _selectedStatus = null;
        }

        public async Task ChangePageAsync(int offset)
        {
            if (IsDetailView)
            {
                await GoToPageAsync(SelectedPage + offset + 1);
            }
        }

        public async Task GoToPageAsync(int pageNumber)
        {
#if DEBUG
            Debug.WriteLine($"[Collection.PageJump] REQUEST requestedPage={pageNumber} selectedPage={SelectedPage + 1} detail={IsDetailView} updating={IsUpdating} pageCount={PageCount}");
#endif
            if (!IsDetailView || IsUpdating || pageNumber < 1 || pageNumber > PageCount)
            {
#if DEBUG
                var reason = !IsDetailView ? "not_in_detail_view" : IsUpdating ? "already_updating" : "page_out_of_range";
                Debug.WriteLine($"[Collection.PageJump] REJECTED requestedPage={pageNumber} reason={reason} selectedPage={SelectedPage + 1} pageCount={PageCount}");
#endif
                return;
            }
            var page = pageNumber - 1;
            if (page == SelectedPage)
            {
#if DEBUG
                Debug.WriteLine($"[Collection.PageJump] NO_OP reason=already_on_page page={pageNumber}");
#endif
                return;
            }
            SelectedPage = page;
            if (_hasLoadedAllDetailItems)
            {
#if DEBUG
                Debug.WriteLine($"[Collection.PageJump] APPLY source=local requestedPage={pageNumber} offset={page * 24}");
#endif
                UpdateDetailPageFromLocal();
            }
            else
            {
#if DEBUG
                Debug.WriteLine($"[Collection.PageJump] APPLY source=api requestedPage={pageNumber} offset={page * 24}");
#endif
                await LoadDetailPageAsync();
            }
#if DEBUG
            Debug.WriteLine($"[Collection.PageJump] COMPLETE requestedPage={pageNumber} selectedPage={SelectedPage + 1} pageCount={PageCount} visibleGroups={PagedSubjectCollection.Count} visibleItems={(PagedSubjectCollection.Count == 0 ? 0 : PagedSubjectCollection[0].Items?.Count ?? 0)}");
#endif
        }

        private async Task LoadDetailPageAsync()
        {
            if (!IsDetailView || !_selectedStatus.HasValue) return;
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }

            try
            {
                SelectedPage = Math.Min(SelectedPage, PageCount - 1);
#if DEBUG
                Debug.WriteLine($"[Collection.PageLoad] START page={SelectedPage + 1} offset={SelectedPage * 24} limit=24 status={_selectedStatus.Value}");
#endif
                IsLoading = true;
                IsUpdating = true;
                var page = await BangumiApi.BgmApi.Collections(SubjectType, _selectedStatus.Value, SelectedPage * 24, 24);
                _detailTotal = page.Count;
                _detailPageOffset = page.FetchedOffset;
                _detailNextApiOffset = page.FetchedOffset + page.FetchedCount;
                _allDetailItems.Clear();
                _detailItemIds.Clear();
                AppendUniqueDetailItems(page.Items);
                PagedSubjectCollection.Clear();
                page.ActionLabel = GroupActionLabel;
                page.CanOpenPageSelector = true;
                page.HeaderLabel = $"第 {SelectedPage + 1} 页";
                PagedSubjectCollection.Add(page);
                NotifyPageStateChanged();
#if DEBUG
                Debug.WriteLine($"[Collection.PageLoad] SUCCESS requestedOffset={SelectedPage * 24} fetchedOffset={page.FetchedOffset} fetchedCount={page.FetchedCount} total={page.Count} visibleItems={page.Items?.Count ?? 0} selectedPage={SelectedPage + 1} pageCount={PageCount}");
#endif
            }
            catch (Exception e)
            {
#if DEBUG
                Debug.WriteLine($"[Collection.PageLoad] FAILURE page={SelectedPage + 1} exceptionType={e.GetType().FullName} hresult=0x{e.HResult:X8}");
#endif
                NotificationHelper.Notify("获取收藏失败！\n" + e.Message.Replace("\r\n\r\n", "\r\n").TrimEnd('\n').TrimEnd('\r'), NotifyType.Error);
                Bangumi.Api.Common.DebugOutput.WriteLine(e.Message);
            }
            finally
            {
                IsUpdating = false;
                IsLoading = false;
#if DEBUG
                Debug.WriteLine($"[Collection.PageLoad] END page={SelectedPage + 1} updating={IsUpdating} visibleGroups={PagedSubjectCollection.Count}");
#endif
            }
        }

        private void AppendUniqueDetailItems(IEnumerable<SubjectBaseE> items)
        {
            foreach (var item in items ?? Enumerable.Empty<SubjectBaseE>())
            {
                if (item != null && _detailItemIds.Add(item.SubjectId))
                {
                    _allDetailItems.Add(item);
                }
            }
        }

        /// <summary>
        /// 根据下拉框返回所选择的收藏类型
        /// </summary>
        /// <returns></returns>
        private SubjectType SubjectType => SelectedIndex switch
        {
            0 => SubjectType.Anime,
            1 => SubjectType.Book,
            2 => SubjectType.Music,
            3 => SubjectType.Game,
            4 => SubjectType.Real,
            _ => throw new ArgumentOutOfRangeException("No such subject type.")
        };

        /// <summary>
        /// 显示各收藏状态的前五条。
        /// </summary>
        public async Task PopulateSubjectCollectionAsync()
        {
            if (NetworkHelper.IsOffline)
            {
                return;
            }
            try
            {
                IsLoading = true;
                CollectionE current = await BangumiApi.BgmApi.Collections(SubjectType, true);
                ApplyPreviewCollection(current);
                if (IsDetailView)
                {
                    _allDetailItems.Clear();
                    _hasLoadedAllDetailItems = false;
                    await LoadDetailPageAsync();
                    if (HasActiveDetailOptions)
                    {
                        await EnsureAllDetailItemsAsync();
                        UpdateDetailPageFromLocal();
                    }
                }
            }
            catch (Exception e)
            {
                NotificationHelper.Notify("获取用户收藏失败！\n" + e.Message.Replace("\r\n\r\n", "\r\n").TrimEnd('\n').TrimEnd('\r'),
                                          NotifyType.Error);
                Bangumi.Api.Common.DebugOutput.WriteLine(e.Message);
            }
            finally
            {
                IsLoading = false;
            }
        }

        public void PopulateSubjectCollectionFromCache()
        {
            CollectionE cache = BangumiApi.BgmCache.Collections(SubjectType);
            if (cache != null && !cache.Collects.SequenceEqualExT(SubjectCollection.ToList()))
            {
                //清空原数据
                SubjectCollection.Clear();
                foreach (var status in cache.Collects)
                {
                    SubjectCollection.Add(new Collection
                    {
                        Status = status.Status,
                        Count = status.Count,
                        Items = status.Items.Take(5).ToList()
                    });
                }
                _detailTotal = 0;
                UpdatePagedSubjectCollection();
            }
        }

        private void ApplyPreviewCollection(CollectionE collection)
        {
            SubjectCollection.Clear();
            foreach (var status in collection.Collects)
            {
                SubjectCollection.Add(new Collection
                {
                    Status = status.Status,
                    Count = status.Count,
                    Items = status.Items.Take(5).ToList()
                });
            }
            _detailTotal = 0;
            UpdatePagedSubjectCollection();
        }

        /// <summary>
        /// 更新条目的收藏状态
        /// </summary>
        /// <param name="subject"></param>
        /// <param name="collectionStatus"></param>
        public async Task UpdateCollectionStatus(SubjectBaseE subject, CollectionStatusType collectionStatus)
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            if (subject == null)
            {
                return;
            }
            // 由于服务器原因，导致条目在多个类别下出现，则有不属于同一类别的存在，则进行更新
            var cols = SubjectCollection.Where(sub => sub.Items.FirstOrDefault(it => it.SubjectId == subject.SubjectId) != null).ToList();
            if (cols.All(c => c.Status.Id == collectionStatus))
            {
                return;
            }
            var col = cols.FirstOrDefault(c => c.Status.Id != collectionStatus);
            IsUpdating = true;
            // 更新收藏状态成功后将条目从原类别中删除
            CollectionStatusE collectionStatusE = null;
            try
            {
                collectionStatusE = await BangumiApi.BgmApi.UpdateStatus(subject.SubjectId.ToString(), collectionStatus);
                NotificationHelper.Notify($"标记 {Converters.StringOneOrTwo(subject.Subject.NameCn, subject.Subject.Name)} {collectionStatusE.Status.Id.GetDesc(subject.Subject.Type)} 成功！");
            }
            catch (Exception e)
            {
                NotificationHelper.Notify($"标记 {Converters.StringOneOrTwo(subject.Subject.NameCn, subject.Subject.Name)} {collectionStatus.GetDesc(subject.Subject.Type)} 失败！\n" + e.Message,
                                          NotifyType.Error);
            }
            if (collectionStatusE is CollectionStatusE)
            {
                if (IsDetailView)
                {
                    await PopulateSubjectCollectionAsync();
                    IsUpdating = false;
                    return;
                }
                if (col == null)
                {
                    IsUpdating = false;
                    return;
                }
                col.Items.Remove(subject);
                col.Count--;
                var index = SubjectCollection.IndexOf(col);
                SubjectCollection.Remove(col);
                if (col.Items.Count != 0)
                {
                    SubjectCollection.Insert(index, col);
                }
                // 找到新所属类别，有则加入，无则新增
                var newCol = SubjectCollection.FirstOrDefault(sub =>
                    sub.Status.Id == collectionStatusE.Status.Id);
                if (newCol != null)
                {
                    newCol.Items.Insert(0, subject);
                    newCol.Count++;
                    index = SubjectCollection.IndexOf(newCol);
                    SubjectCollection.Remove(newCol);
                    SubjectCollection.Insert(index, newCol);
                }
                else
                {
                    newCol = new Collection
                    {
                        Items = new List<SubjectBaseE> { subject },
                        Status = collectionStatusE.Status,
                        Count = 1
                    };
                    SubjectCollection.Add(newCol);
                }
                UpdatePagedSubjectCollection();
            }
            IsUpdating = false;
        }


    }
}
