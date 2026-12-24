using Bangumi.Api;
using Bangumi.Api.Common;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.ContentDialogs;
using Bangumi.Controls;
using Bangumi.Helper;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Threading;
using Windows.UI.Xaml.Controls;

namespace Bangumi.ViewModels
{
    public class EpisodeViewModel : ViewModelBase
    {
        private static readonly TimeSpan SectionTimeout = TimeSpan.FromSeconds(25);
        private static readonly TimeSpan CollectionStatusTimeout = TimeSpan.FromSeconds(60);
        private CancellationTokenSource _loadCancellation;
        private CancellationTokenSource _statusCancellation;
        private int _loadGeneration;
        private int _statusGeneration;
        internal int LoadGeneration => _loadGeneration;
        private readonly Dictionary<string, int> _sectionVersions = new Dictionary<string, int>();
        private SubjectLarge _subjectData;
        private Progress _latestProgress;
        private string _episodesStatus = string.Empty;
        private string _progressStatus = string.Empty;
        private string _collectionLoadStatus = string.Empty;
        public string EpisodesStatus { get => _episodesStatus; private set => Set(ref _episodesStatus, value); }
        public string ProgressStatus { get => _progressStatus; private set => Set(ref _progressStatus, value); }
        public string CollectionLoadStatus { get => _collectionLoadStatus; private set => Set(ref _collectionLoadStatus, value); }
        public bool EpisodesFailed => EpisodesStatus.StartsWith("章节加载失败", StringComparison.Ordinal);
        public bool ProgressFailed => ProgressStatus.StartsWith("章节进度加载失败", StringComparison.Ordinal);

        public void CancelPendingLoads() => CancelPendingLoads(false);

        private void CancelPendingLoads(bool preserveStatus)
        {
            _loadGeneration++;
            _loadCancellation?.Cancel();
            _loadCancellation?.Dispose();
            _loadCancellation = null;
            if (EpisodesStatus.StartsWith("正在加载", StringComparison.Ordinal)) SetSectionState("episodes", "章节加载失败，请重试");
            if (ProgressStatus.StartsWith("正在加载", StringComparison.Ordinal)) SetSectionState("progress", "章节进度加载失败，请重试");
            if (!preserveStatus)
            {
                _statusGeneration++;
                _statusCancellation?.Cancel();
                _statusCancellation = null;
                if (CollectionLoadStatus.StartsWith("正在加载", StringComparison.Ordinal)) SetSectionState("status", "收藏状态加载失败，请刷新重试");
            }
            if (Detail?.CharactersStatus?.StartsWith("正在加载", StringComparison.Ordinal) == true) SetSectionState("characters", "角色资料加载失败，请重试");
            if (Detail?.StaffStatus?.StartsWith("正在加载", StringComparison.Ordinal) == true) SetSectionState("staff", "演职资料加载失败，请重试");
            if (Detail?.BlogsStatus?.StartsWith("正在加载", StringComparison.Ordinal) == true) SetSectionState("blogs", "评论加载失败，请重试");
            IsLoading = false;
            IsDetailLoading = false;
            IsProgressLoading = false;
            if (!preserveStatus) IsStatusLoading = false;
        }

        internal void TimeoutLoadIfCurrent(int generation, string id)
        {
            if (!IsCurrentLoad(generation, id)) return;
            DebugOutput.WriteLine("[Episode.Load] DEADLINE_REACHED pending_sections_canceled=true");
            CancelPendingLoads(true);
            ResumeLoads();
        }

        public void ResumeLoads()
        {
            if (_loadCancellation != null || _subjectData == null) return;
            _loadGeneration++;
            _loadCancellation = new CancellationTokenSource();
        }

        private static SubjectLarge CopySubject(SubjectLarge s)
        {
            if (s == null) return null;
            return new SubjectLarge { Id = s.Id, Url = s.Url, Type = s.Type, Name = s.Name, NameCn = s.NameCn,
                Summary = s.Summary, AirDate = s.AirDate, AirWeekday = s.AirWeekday, Images = s.Images,
                Tags = s.Tags, EpsCount = s.EpsCount, VolsCount = s.VolsCount, Rank = s.Rank,
                Rating = s.Rating, Collection = s.Collection, Eps = s.Eps, Characters = s.Characters,
                Staff = s.Staff, Blogs = s.Blogs, Topics = s.Topics };
        }

        private void PublishSubject(string id)
        {
            if (_subjectData == null) return;
            BangumiApi.BgmApi.StoreSubject(id, CopySubject(_subjectData));
            ProcessSubject(_subjectData);
            if (_latestProgress != null) ProcessProgress(_latestProgress);
        }

        private void SetSectionState(string section, string state)
        {
            switch (section)
            {
                case "episodes": EpisodesStatus = state; OnPropertyChanged(nameof(EpisodesFailed)); break;
                case "progress": ProgressStatus = state; OnPropertyChanged(nameof(ProgressFailed)); break;
                case "status":
                    CollectionLoadStatus = state;
                    OnPropertyChanged(nameof(CollectionStatusText));
                    OnPropertyChanged(nameof(CollectionStatusToolTip));
                    break;
                case "characters": if (Detail != null) Detail.CharactersStatus = state; break;
                case "staff": if (Detail != null) Detail.StaffStatus = state; break;
                case "blogs": if (Detail != null) Detail.BlogsStatus = state; break;
            }
            Detail?.NotifyChanged();
            OnPropertyChanged(nameof(Detail));
        }

        private bool IsCurrentLoad(int generation, string id) =>
            generation == _loadGeneration && _loadCancellation != null && !_loadCancellation.IsCancellationRequested && SubjectId == id;

        private bool IsCurrentStatusLoad(int generation, string id) =>
            generation == _statusGeneration && _statusCancellation != null && !_statusCancellation.IsCancellationRequested && SubjectId == id;

        private async Task RunSectionAsync<T>(string section, string label, Func<CancellationToken, Task<T>> request, Action<T> apply,
            Func<T, bool> isEmpty = null, Func<bool> isCurrentScope = null)
        {
            var id = SubjectId;
            var generation = _loadGeneration;
            if (_loadCancellation == null) return;
            var token = _loadCancellation.Token;
            var version = _sectionVersions.TryGetValue(section, out var oldVersion) ? oldVersion + 1 : 1;
            _sectionVersions[section] = version;
            if (section == "progress") IsProgressLoading = true;
            SetSectionState(section, "正在加载" + label + "…");
            var sectionCancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
            var requestToken = sectionCancellation.Token;
            Task<T> task = null;
            var timer = System.Diagnostics.Stopwatch.StartNew();
            DebugOutput.WriteLine($"[Episode.Section] START section={section}");
            try
            {
                task = request(requestToken);
                var delay = Task.Delay(SectionTimeout, token);
                if (await Task.WhenAny(task, delay) != task)
                {
                    token.ThrowIfCancellationRequested();
                    sectionCancellation.Cancel();
                    throw new TimeoutException(label + "加载超时");
                }
                var result = await task;
                if (!IsCurrentLoad(generation, id) || _sectionVersions[section] != version) return;
                if (isCurrentScope != null && !isCurrentScope())
                {
                    SetSectionState(section, label + "加载失败，请重试");
                    DebugOutput.WriteLine($"[Episode.Section] DISCARDED section={section} reason=user_scope_changed");
                    return;
                }
                apply(result);
                SetSectionState(section, isEmpty != null && isEmpty(result) ? "暂无" + label : string.Empty);
                DebugOutput.WriteLine($"[Episode.Section] DONE section={section} elapsed_ms={timer.ElapsedMilliseconds}");
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (!IsCurrentLoad(generation, id) || _sectionVersions[section] != version) return;
                SetSectionState(section, label + "加载失败，请重试");
                DebugOutput.WriteLine($"[Episode.Section] FAILED section={section} elapsed_ms={timer.ElapsedMilliseconds} type={ex.GetType().Name}");
            }
            finally
            {
                if (section == "progress" && IsCurrentLoad(generation, id) && _sectionVersions[section] == version)
                    IsProgressLoading = false;
                if (task != null)
                    _ = task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                sectionCancellation.Cancel();
                sectionCancellation.Dispose();
            }
        }

        public Task RetryEpisodesAsync() => LoadEpisodesAsync();
        public Task RetryProgressAsync() => LoadProgressAsync();
        private Task LoadEpisodesAsync() => RunSectionAsync("episodes", "章节", token => BangumiApi.BgmApi.SubjectEpisodes(SubjectId, token),
            items => { _subjectData.Eps = items; PublishSubject(SubjectId); }, items => items == null || items.Count == 0);
        private Task LoadProgressAsync()
        {
            var userId = CurrentLoggedInUserId;
            var apiVersion = BangumiApi.BgmApi.UserDataReadVersion;
            bool IsCurrentUserScope() => userId > 0 && CurrentLoggedInUserId == userId &&
                apiVersion == BangumiApi.BgmApi.UserDataReadVersion;
            return RunSectionAsync("progress", "章节进度", token => BangumiApi.BgmApi.Progress(SubjectId, true, token),
                progress => { _latestProgress = progress; ProcessProgress(progress); },
                progress => progress?.Eps == null || progress.Eps.Count == 0, IsCurrentUserScope);
        }

        private int CurrentLoggedInUserId => BangumiApi.BgmOAuth.IsLogin ? BangumiApi.BgmOAuth.MyToken?.UserId ?? 0 : 0;

        public void RetryDetailSection(string section) { _ = LoadDetailSectionAsync(section); }
        private Task LoadDetailSectionAsync(string section)
        {
            switch (section)
            {
                case "characters": return RunSectionAsync("characters", "角色资料", _ => BangumiApi.BgmApi.SubjectCharacters(SubjectId),
                    items => { _subjectData.Characters = items; PublishSubject(SubjectId); }, items => items == null || items.Count == 0);
                case "staff": return RunSectionAsync("staff", "演职资料", _ => BangumiApi.BgmApi.SubjectStaff(SubjectId),
                    items => { _subjectData.Staff = items; PublishSubject(SubjectId); }, items => items == null || items.Count == 0);
                case "blogs": return RunSectionAsync("blogs", "评论", _ => BangumiApi.BgmApi.SubjectBlogPreview(SubjectId),
                    items => { _subjectData.Blogs = items ?? new List<Blog>(); PublishSubject(SubjectId); }, items => items == null || items.Count == 0);
                default: return Task.CompletedTask;
            }
        }

        #region 属性
        public ObservableCollection<GroupedEpisode> GroupedEps { get; private set; } = new ObservableCollection<GroupedEpisode>();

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

        private bool _isDetailLoading;
        public bool IsDetailLoading
        {
            get => _isDetailLoading;
            set => Set(ref _isDetailLoading, value);
        }

        private bool _isProgressLoading;
        public bool IsProgressLoading
        {
            get => _isProgressLoading;
            set => Set(ref _isProgressLoading, value);
        }

        private bool _isStatusLoading;
        public bool IsStatusLoading
        {
            get => _isStatusLoading;
            set => Set(ref _isStatusLoading, value);
        }

        private bool _isUpdating;
        public bool IsUpdating
        {
            get => _isUpdating;
            set => Set(ref _isUpdating, value);
        }

        private string _subjectId;
        public string SubjectId
        {
            get => _subjectId;
            set => Set(ref _subjectId, value);
        }

        private SubjectType _subjectType;
        public SubjectType SubjectType
        {
            get => _subjectType;
            set => Set(ref _subjectType, value);
        }

        private string _imageSource;
        public string ImageSource
        {
            get => _imageSource;
            set => Set(ref _imageSource, value);
        }

        private string _name;
        public string Name
        {
            get => _name;
            set => Set(ref _name, value);
        }

        private string _airDate;
        public string AirDate
        {
            get => _airDate;
            set => Set(ref _airDate, value);
        }

        private string _airTime;
        public string AirTime
        {
            get => _airTime;
            set => Set(ref _airTime, value);
        }

        private string _summary;
        public string Summary
        {
            get => _summary;
            set => Set(ref _summary, value);
        }

        private double _score;
        public double Score
        {
            get => _score;
            set => Set(ref _score, value);
        }

        private string _ratingCount;
        public string RatingCount
        {
            get => _ratingCount;
            set => Set(ref _ratingCount, value);
        }

        public ObservableCollection<SimpleRate> OthersRates { get; private set; } = new ObservableCollection<SimpleRate>();

        private string _othersCollection;
        public string OthersCollection
        {
            get => _othersCollection;
            set => Set(ref _othersCollection, value);
        }

        // 书籍类型的条目使用
        private int? _chapCount;
        /// <summary>
        /// 章节数
        /// </summary>
        public int? ChapCount
        {
            get => _chapCount;
            set
            {
                if (Set(ref _chapCount, value))
                {
                    OnPropertyChanged(nameof(ChapCountString));
                }
            }
        }
        /// <inheritdoc cref="ChapCount"/>
        public string ChapCountString
        {
            get => ChapCount?.ToString() ?? "??";
        }

        private int? _volCount;
        /// <summary>
        /// 单行本数
        /// </summary>
        public int? VolCount
        {
            get => _volCount;
            set
            {
                if (Set(ref _volCount, value))
                {
                    OnPropertyChanged(nameof(VolCountString));
                }
            }
        }
        /// <inheritdoc cref="VolCount"/>
        public string VolCountString
        {
            get => VolCount?.ToString() ?? "??";
        }

        private int _chapStatus;
        /// <summary>
        /// 章节状态
        /// </summary>
        public int ChapStatus
        {
            get => _chapStatus;
            set
            {
                if (value >= 0)
                {
                    Set(ref _chapStatus, value);
                }
                else
                {
                    OnPropertyChanged();
                }
            }
        }

        private int _volStatus;
        /// <summary>
        /// 单行本状态
        /// </summary>
        public int VolStatus
        {
            get => _volStatus;
            set
            {
                if (value >= 0)
                {
                    Set(ref _volStatus, value);
                }
                else
                {
                    OnPropertyChanged();
                }
            }
        }

        // 详情
        private DetailViewModel _detail;
        public DetailViewModel Detail
        {
            get => _detail;
            set { if (Set(ref _detail, value)) OnPropertyChanged(nameof(CanOpenDetail)); }
        }
        public bool CanOpenDetail => Detail != null;

        // 收藏状态，评分，吐槽
        private CollectionStatusType? _collectionStatus;
        private void SetCollectionStatus(CollectionStatusType? value)
        {
            Set(ref _collectionStatus, value);
            OnPropertyChanged(nameof(CollectionStatusText));
            OnPropertyChanged(nameof(CollectionStatusToolTip));
            OnPropertyChanged(nameof(CollectionStatusIcon));
        }

        public string CollectionStatusText => CollectionLoadStatus.StartsWith("收藏状态加载失败", StringComparison.Ordinal)
            ? "收藏状态未知" : _collectionStatus?.GetDesc(SubjectType) ?? "收藏";

        public string CollectionStatusToolTip => CollectionLoadStatus.StartsWith("收藏状态加载失败", StringComparison.Ordinal)
            ? CollectionLoadStatus : CollectionStatusText;

        public string CollectionStatusIcon => _collectionStatus switch
        {
            CollectionStatusType.Dropped => "\uE007",
            null => "\uE006",
            _ => "\uE00B",
        };
        #endregion


        public void InitViewModel()
        {
            IsLoading = false;
            EpisodesStatus = string.Empty;
            ProgressStatus = string.Empty;
            CollectionLoadStatus = string.Empty;
            Detail = null;
            ImageSource = string.Empty;
            Name = string.Empty;
            AirDate = string.Empty;
            AirTime = string.Empty;
            Summary = string.Empty;
            OthersRates.Clear();
            OthersCollection = string.Empty;
            Score = 0;
            RatingCount = string.Empty;
            // 收藏状态，评分，吐槽
            SetCollectionStatus(null);
            GroupedEps.Clear();
        }


        /// <summary>
        /// 更新收藏状态、评分、吐槽
        /// </summary>
        public async void EditCollectionStatus()
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            if (!BangumiApi.BgmOAuth.IsLogin)
            {
                NotificationHelper.Notify("请先登录！", NotifyType.Warn);
                return;
            }
            var subjectStatus = BangumiApi.BgmApi.Status(SubjectId);
            var commonTags = BangumiApi.BgmCache.Subject(SubjectId)?.Tags;
            CollectionEditContentDialog collectionEditContentDialog = new CollectionEditContentDialog(
                this.SubjectType, SubjectId, subjectStatus, commonTags,
                () => BangumiApi.BgmApi.SubjectTags(SubjectId),
                () => BangumiApi.BgmApi.UserTags(SubjectId, this.SubjectType))
            {
                Title = this.Name,
            };
            MainPage.RootPage.HasDialog = true;
            var dialogResult = await collectionEditContentDialog.ShowAsync();
            if (collectionEditContentDialog.WasDeleted)
            {
                SetCollectionStatus(null);
                SetSectionState("status", "尚未收藏");
                NotificationHelper.Notify($"已将 {collectionEditContentDialog.Title} 从收藏中删除。");
            }
            else if (ContentDialogResult.Primary == dialogResult &&
                collectionEditContentDialog.CollectionStatus != null)
            {
                IsUpdating = true;
                IsStatusLoading = true;
                // 若状态修改为看过，且设置启用，则批量修改正片章节状态为看过
                if (collectionEditContentDialog.CollectionStatus.Value == CollectionStatusType.Collect && SettingHelper.EpsBatch &&
                    subjectStatus.Status == TaskStatus.RanToCompletion && subjectStatus.Result?.Status?.Id != CollectionStatusType.Collect)
                {
                    var selectedEps = GroupedEps.SelectMany(g => g.Where(ep => ep.Type == EpisodeType.本篇 && ep.EpStatus == EpStatusType.remove));
                    int epId = selectedEps.LastOrDefault()?.Id ?? 0;
                    string epsId = string.Join(',', selectedEps.Select(it => it.Id));
                    if (!string.IsNullOrEmpty(epsId))
                    {
                        try
                        {
                            if (await BangumiApi.BgmApi.UpdateProgressBatch(epId, epsId))
                            {
                                foreach (var episode in selectedEps)
                                {
                                    episode.EpStatus = EpStatusType.watched;
                                }
                                NotificationHelper.Notify("批量标记章节看过成功！");
                            }
                        }
                        catch (Exception e)
                        {
                            NotificationHelper.Notify("批量标记章节看过失败！\n错误信息：" + e.Message,
                                                      NotifyType.Error);
                        }
                    }
                    else
                    {
                        NotificationHelper.Notify("无章节需要标记！");
                    }
                }
                try
                {
                    var collectionStatusE = await BangumiApi.BgmApi.UpdateStatus(SubjectId,
                       collectionEditContentDialog.CollectionStatus.Value,
                       collectionEditContentDialog.Comment,
                       collectionEditContentDialog.Rate.ToString(),
                       collectionEditContentDialog.Privacy ? "1" : "0",
                       string.Join(" ", collectionEditContentDialog.Tags));
                    SetCollectionStatus(collectionStatusE.Status.Id);
                    SetSectionState("status", string.Empty);
                    NotificationHelper.Notify($"标记 {collectionEditContentDialog.Title} {collectionStatusE.Status.Id.GetDesc(this.SubjectType)} 成功！");
                }
                catch (Exception e)
                {
                    NotificationHelper.Notify($"标记 {collectionEditContentDialog.Title} {collectionEditContentDialog.CollectionStatus?.GetDesc(this.SubjectType)} 失败！\n" + e.Message,
                                              NotifyType.Error);
                }
                IsStatusLoading = false;
                IsUpdating = false;
            }
            MainPage.RootPage.HasDialog = false;
        }

        /// <summary>
        /// 更新章节状态
        /// </summary>
        /// <param name="ep"></param>
        /// <param name="status">状态</param>
        public async Task UpdateEpStatus(EpisodeWithEpStatus ep, EpStatusType status)
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            if (ep != null)
            {
                try
                {
                    IsUpdating = true;
                    if (await BangumiApi.BgmApi.UpdateProgress(ep.Id.ToString(), status))
                    {
                        ep.EpStatus = status;
                        NotificationHelper.Notify($"标记 ep.{ep.Sort} {Converters.StringOneOrTwo(ep.NameCn, ep.Name)} {status.GetCnName()}成功");
                    }
                    else
                    {
                        NotificationHelper.Notify($"标记 ep.{ep.Sort} {Converters.StringOneOrTwo(ep.NameCn, ep.Name)} {status.GetCnName()}失败，请重试！",
                                                  NotifyType.Warn);
                    }
                }
                catch (Exception e)
                {
                    NotificationHelper.Notify($"标记 ep.{ep.Sort} {Converters.StringOneOrTwo(ep.NameCn, ep.Name)} {status.GetCnName()}失败！\n错误信息：{e.Message}",
                                              NotifyType.Error);
                }
                finally
                {
                    IsUpdating = false;
                }
            }
        }

        /// <summary>
        /// 批量更新章节状态为看过
        /// </summary>
        /// <param name="ep"></param>
        public async Task UpdateEpStatusBatch(EpisodeWithEpStatus ep)
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            if (ep == null)
            {
                return;
            }
            IsUpdating = true;
            var selectedEps = GetSelectedEps();
            string epsId = string.Join(',', selectedEps.Select(it => it.Id.ToString()));
            if (!string.IsNullOrEmpty(epsId))
            {
                try
                {
                    if (await BangumiApi.BgmApi.UpdateProgressBatch(ep.Id, epsId))
                    {
                        foreach (var episode in selectedEps)
                        {
                            episode.EpStatus = EpStatusType.watched;
                        }
                        NotificationHelper.Notify("批量标记章节看过成功！");
                    }
                }
                catch (Exception e)
                {
                    NotificationHelper.Notify("批量标记章节看过失败！\n错误信息：" + e.Message,
                                              NotifyType.Error);
                }
            }
            else
            {
                NotificationHelper.Notify("无章节需要标记！");
            }
            IsUpdating = false;

            // 获取点击看到章节及之前所有未标记的章节
            IEnumerable<EpisodeWithEpStatus> GetSelectedEps()
            {
                foreach (var episode in GroupedEps.SelectMany(g => g.Where(e => e.Type == ep.Type)))
                {
                    if (episode.EpStatus == EpStatusType.remove)
                    {
                        yield return episode;
                    }
                    if (episode.Id == ep.Id)
                    {
                        yield break;
                    }
                }
            }
        }

        /// <summary>
        /// 更新书籍阅读状态
        /// </summary>
        public async Task UpdateBookStatus()
        {
            if (NetworkHelper.IsOffline)
            {
                NotificationHelper.Notify("无网络连接！", NotifyType.Warn);
                return;
            }
            try
            {
                IsUpdating = true;
                if (await BangumiApi.BgmApi.UpdateBookProgress(SubjectId, ChapStatus.ToString(), VolStatus.ToString()))
                {
                    NotificationHelper.Notify($"标记 Chap.{ChapStatus} Vol.{VolStatus} 成功");
                }
                else
                {
                    NotificationHelper.Notify($"标记 Chap.{ChapStatus} Vol.{VolStatus} 失败，请重试！",
                                              NotifyType.Warn);
                }
            }
            catch (Exception e)
            {
                NotificationHelper.Notify($"标记 Chap.{ChapStatus} Vol.{VolStatus} 失败！\n错误信息：{e.Message}",
                                          NotifyType.Error);
            }
            finally
            {
                IsUpdating = false;
            }
        }

        /// <summary>
        /// 加载详情和章节，
        /// 用户进度，收藏状态。
        /// </summary>
        public async Task LoadDetails()
        {
            CancelPendingLoads();
            _loadCancellation = new CancellationTokenSource();
            var generation = _loadGeneration;
            var id = SubjectId;
            _subjectData = CopySubject(BangumiApi.BgmCache.Subject(id));
            _latestProgress = BangumiApi.BgmOAuth.IsLogin ? BangumiApi.BgmCache.Progress(id) : null;
            ProcessSubject(_subjectData);
            if (_latestProgress != null) ProcessProgress(_latestProgress);
            ProcessCollectionStatus(BangumiApi.BgmCache.Status(id));
            if (NetworkHelper.IsOffline)
            {
                SetSectionState("episodes", "离线：无法加载章节");
                SetSectionState("progress", "离线：无法加载章节进度");
                SetSectionState("characters", "离线：无法加载角色资料");
                SetSectionState("staff", "离线：无法加载演职资料");
                SetSectionState("blogs", "离线：无法加载评论");
                return;
            }
            IsLoading = true;
            IsDetailLoading = _subjectData == null;
            IsStatusLoading = BangumiApi.BgmOAuth.IsLogin;
            SetSectionState("status", BangumiApi.BgmOAuth.IsLogin ? "正在加载收藏状态…" : "登录后可加载收藏状态");
            try
            {
                var coreTask = BangumiApi.BgmApi.SubjectCoreWithFallback(id);
                var delay = Task.Delay(SectionTimeout, _loadCancellation.Token);
                if (await Task.WhenAny(coreTask, delay) != coreTask)
                {
                    _ = coreTask.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    if (!IsCurrentLoad(generation, id)) return;
                    throw new TimeoutException("条目基础资料加载超时，请刷新重试。");
                }
                var core = await coreTask;
                if (!IsCurrentLoad(generation, id)) return;
                core.Images = core.Images ?? _subjectData?.Images;
                core.Tags = core.Tags ?? _subjectData?.Tags;
                core.Rating = core.Rating ?? _subjectData?.Rating;
                core.Collection = core.Collection ?? _subjectData?.Collection;
                core.Summary = core.Summary ?? _subjectData?.Summary;
                core.EpsCount = core.EpsCount ?? _subjectData?.EpsCount;
                core.VolsCount = core.VolsCount ?? _subjectData?.VolsCount;
                core.Eps = core.Eps ?? _subjectData?.Eps;
                core.Characters = core.Characters ?? _subjectData?.Characters;
                core.Staff = core.Staff ?? _subjectData?.Staff;
                core.Blogs = core.Blogs ?? _subjectData?.Blogs;
                core.Topics = core.Topics ?? _subjectData?.Topics;
                _subjectData = core;
                PublishSubject(id);
                IsDetailLoading = false;
                IsLoading = false;
                if (BangumiApi.BgmOAuth.IsLogin) _ = LoadStatusAsync(id);
                var tasks = new List<Task> { LoadDetailSectionAsync("characters"),
                    LoadDetailSectionAsync("staff"), LoadDetailSectionAsync("blogs") };
                if (core.Type == SubjectType.Anime || core.Type == SubjectType.Real)
                {
                    tasks.Add(LoadEpisodesAsync());
                    if (BangumiApi.BgmOAuth.IsLogin) tasks.Add(LoadProgressAsync());
                    else SetSectionState("progress", "登录后可加载章节进度");
                }
                else
                {
                    SetSectionState("episodes", string.Empty);
                    SetSectionState("progress", string.Empty);
                }
                await Task.WhenAll(tasks);
            }
            catch (Exception ex)
            {
                if (!IsCurrentLoad(generation, id)) return;
                if (BangumiApi.BgmOAuth.IsLogin && _statusCancellation == null)
                {
                    SetSectionState("status", "收藏状态加载失败，请刷新重试");
                    IsStatusLoading = false;
                }
                if (_subjectData != null)
                {
                    SetSectionState("episodes", "章节加载失败，请重试");
                    SetSectionState("progress", BangumiApi.BgmOAuth.IsLogin ? "章节进度加载失败，请重试" : "登录后可加载章节进度");
                    SetSectionState("characters", "角色资料加载失败，请重试");
                    SetSectionState("staff", "演职资料加载失败，请重试");
                    SetSectionState("blogs", "评论加载失败，请重试");
                }
                NotificationHelper.Notify("加载条目基础资料失败：" + ex.Message, NotifyType.Error);
            }
            finally
            {
                if (IsCurrentLoad(generation, id)) { IsLoading = false; IsDetailLoading = false; }
            }
        }

        private async Task LoadStatusAsync(string id)
        {
            var userId = CurrentLoggedInUserId;
            var generation = _statusGeneration;
            var apiVersion = BangumiApi.BgmApi.UserDataReadVersion;
            var statusCancellation = new CancellationTokenSource();
            _statusCancellation = statusCancellation;
            var statusToken = statusCancellation.Token;
            bool IsCurrentUserScope() => userId > 0 && CurrentLoggedInUserId == userId &&
                apiVersion == BangumiApi.BgmApi.UserDataReadVersion;
            DebugOutput.WriteLine($"[Episode.Collection] START generation={generation} user_scope_valid={IsCurrentUserScope()}");
            using (Bangumi.Networking.PageLoadDeadline.BeginCollectionStatusScope(statusToken))
            try
            {
                var task = BangumiApi.BgmApi.Status(id, true, statusToken);
                var delay = Task.Delay(CollectionStatusTimeout, statusToken);
                if (await Task.WhenAny(task, delay) != task)
                {
                    var current = IsCurrentStatusLoad(generation, id);
                    DebugOutput.WriteLine($"[Episode.Collection] WAIT_ENDED load_current={current} user_scope_valid={IsCurrentUserScope()} canceled={statusToken.IsCancellationRequested}");
                    if (current) SetSectionState("status", "收藏状态加载失败，请刷新重试");
                    if (!statusToken.IsCancellationRequested) statusCancellation.Cancel();
                    _ = task.ContinueWith(t => { var ignored = t.Exception; }, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously);
                    return;
                }
                var status = await task;
                if (!IsCurrentStatusLoad(generation, id) || !IsCurrentUserScope())
                {
                    DebugOutput.WriteLine($"[Episode.Collection] DISCARDED load_current={IsCurrentStatusLoad(generation, id)} user_scope_valid={IsCurrentUserScope()}");
                    if (IsCurrentStatusLoad(generation, id)) SetSectionState("status", "收藏状态加载失败，请刷新重试");
                    return;
                }
                ProcessCollectionStatus(status);
                SetSectionState("status", status == null ? "尚未收藏" : string.Empty);
                DebugOutput.WriteLine($"[Episode.Collection] APPLIED has_status={(status != null)} has_status_id={(status?.Status != null)} binding_has_value={_collectionStatus.HasValue}");
            }
            catch (Exception ex)
            {
                if (IsCurrentStatusLoad(generation, id)) SetSectionState("status", "收藏状态加载失败，请刷新重试");
                DebugOutput.WriteLine($"[Episode.Section] FAILED section=status type={ex.GetType().Name} load_current={IsCurrentStatusLoad(generation, id)} user_scope_valid={IsCurrentUserScope()} canceled={statusToken.IsCancellationRequested}");
            }
            finally
            {
                var current = generation == _statusGeneration && ReferenceEquals(_statusCancellation, statusCancellation) && SubjectId == id;
                if (current) { _statusCancellation = null; IsStatusLoading = false; }
                if (!statusToken.IsCancellationRequested) statusCancellation.Cancel();
                statusCancellation.Dispose();
            }
        }

        /// <summary>
        /// 从缓存加载详情和章节，
        /// 用户进度，收藏状态。
        /// </summary>
        public void LoadDetailsFromCache()
        {
            var subject = BangumiApi.BgmCache.Subject(SubjectId);
            ProcessSubject(subject);
            if (subject != null &&
                (subject.Type == SubjectType.Anime ||
                subject.Type == SubjectType.Real))
            {
                ProcessProgress(BangumiApi.BgmCache.Progress(SubjectId));
            }
            ProcessCollectionStatus(BangumiApi.BgmCache.Status(SubjectId));
        }

        /// <summary>
        /// 处理条目信息
        /// </summary>
        /// <param name="subject"></param>
        private void ProcessSubject(SubjectLarge subject)
        {
            if (subject == null || subject.Id.ToString() != SubjectId)
            {
                return;
            }
            // 条目标题
            Name = Converters.StringOneOrTwo(subject.NameCn, subject.Name);
            // 条目图片
            ImageSource = subject.Images?.Common;
            // 放送日期
            AirDate = subject.AirDate;
            AirTime = subject.AirWeekdayCn;
            // 条目简介
            if (!string.IsNullOrEmpty(subject.Summary))
            {
                Summary = subject.Summary.Length > 80 ? (subject.Summary.Substring(0, 80) + "...") : subject.Summary;
            }
            else
            {
                Summary = "暂无简介";
            }
            if (subject.Rating?.Count != null)
            {
                Score = subject.Rating.Score;
                var simpleRates = new List<SimpleRate>
                {
                    new SimpleRate {Count = subject.Rating.Count._10, Score = 10},
                    new SimpleRate {Count = subject.Rating.Count._9, Score = 9},
                    new SimpleRate {Count = subject.Rating.Count._8, Score = 8},
                    new SimpleRate {Count = subject.Rating.Count._7, Score = 7},
                    new SimpleRate {Count = subject.Rating.Count._6, Score = 6},
                    new SimpleRate {Count = subject.Rating.Count._5, Score = 5},
                    new SimpleRate {Count = subject.Rating.Count._4, Score = 4},
                    new SimpleRate {Count = subject.Rating.Count._3, Score = 3},
                    new SimpleRate {Count = subject.Rating.Count._2, Score = 2},
                    new SimpleRate {Count = subject.Rating.Count._1, Score = 1}
                };
                int sumCount = simpleRates.Sum(s => s.Count);
                RatingCount = "x" + sumCount.ToString();
                OthersRates.Clear();
                foreach (var item in simpleRates)
                {
                    item.Ratio = (double)item.Count * 100 / sumCount;
                    OthersRates.Add(item);
                }
            }
            if (subject.Collection != null)
            {
                OthersCollection = subject.Collection.Wish + "想看/" +
                                   subject.Collection.Collect + "看过/" +
                                   subject.Collection.Doing + "在看/" +
                                   subject.Collection.OnHold + "搁置/" +
                                   subject.Collection.Dropped + "抛弃";
            }

            SubjectType = subject.Type;
            // 详情
            var infoList = new List<(string, string)>();
            if (!string.IsNullOrEmpty(subject.NameCn))
            {
                infoList.Add(("中文名", subject.NameCn));
            }
            infoList.Add(("作品分类", subject.Type.GetDesc()));
            if (subject.Type == SubjectType.Anime || subject.Type == SubjectType.Real)
            {
                if (subject.AirDate != "0000-00-00")
                {
                    infoList.Add(("放送开始", subject.AirDate));
                }
                if (subject.AirWeekday != 0)
                {
                    infoList.Add(("放送星期", subject.AirWeekdayCn));
                }
                if (subject.Eps != null)
                {
                    infoList.Add(("话数", subject.Eps.Count.ToString()));
                }
            }
            else if (subject.Type == SubjectType.Book)
            {
                infoList.Add(("发售日", subject.AirDate));
            }
            else if (subject.Type == SubjectType.Music)
            {
                infoList.Add(("发售日期", subject.AirDate));
            }
            else if (subject.Type == SubjectType.Game)
            {
                infoList.Add(("发行日期", subject.AirDate));
            }
            string info = string.Join(Environment.NewLine, infoList.Select(it => it.Item1 + "：" + it.Item2));
            if (Detail == null || Detail.SubjectId != subject.Id.ToString())
            {
                var detailSubjectId = subject.Id.ToString();
                Detail = new DetailViewModel
                {
                    SubjectId = detailSubjectId,
                    RetrySection = section => { if (SubjectId == detailSubjectId) RetryDetailSection(section); },
                    CancelPendingLoads = () => { if (SubjectId == detailSubjectId) CancelPendingLoads(); },
                    ResumeLoads = () => { if (SubjectId == detailSubjectId) ResumeLoads(); }
                };
            }
            Detail.Name = subject.Name;
            Detail.NameCn = subject.NameCn;
            Detail.Summary = subject.Summary;
            Detail.Info = info;
            Detail.Tags = subject.Tags;
            Detail.Characters = subject.Characters;
            Detail.Staffs = subject.Staff;
            Detail.Blogs = subject.Blogs;
            Detail.Topics = subject.Topics;
            Detail.NotifyChanged();
            OnPropertyChanged(nameof(Detail));

            // 章节
            if (subject.Eps != null)
            {
                var eps = new List<EpisodeWithEpStatus>();
                foreach (var ep in subject.Eps)
                {
                    eps.Add(EpisodeWithEpStatus.FromEpisode(ep));
                }
                var groupEps = eps.GroupBy(ep => ep.Type)
                    .OrderBy(g => g.Key)
                    .Select(g => new GroupedEpisode(g) { Key = g.Key.GetDesc() });
                if (!groupEps.SequenceEqualExT(GroupedEps))
                {
                    GroupedEps.Clear();
                    foreach (var item in groupEps)
                    {
                        GroupedEps.Add(item);
                    }
                }
            }
            // 书籍信息
            ChapCount = subject.EpsCount;
            VolCount = subject.VolsCount;
        }

        private void ProcessCollectionStatus(CollectionStatusE collectionStatusE)
        {
            SetCollectionStatus(collectionStatusE?.Status?.Id);
            DebugOutput.WriteLine($"[Episode.Collection] BINDING_UPDATED has_status={(collectionStatusE != null)} has_status_id={(collectionStatusE?.Status != null)} binding_has_value={_collectionStatus.HasValue}");
            if (collectionStatusE != null)
            {
                ChapStatus = collectionStatusE.EpStatus;
                VolStatus = collectionStatusE.VolStatus;
            }
        }

        /// <summary>
        /// 处理用户章节状态
        /// </summary>
        /// <param name="subject"></param>
        /// <param name="progress"></param>
        private void ProcessProgress(Progress progress)
        {
            if (progress?.Eps == null || progress.SubjectId.ToString() != SubjectId)
            {
                return;
            }
            foreach (var group in GroupedEps) //用户观看状态
            {
                foreach (EpisodeWithEpStatus ep in group)
                {
                    var prog = progress.Eps?.Where(p => p.Id == ep.Id).FirstOrDefault();
                    ep.EpStatus = prog?.Status?.Id ?? EpStatusType.remove;
                }
            }
        }
    }

    public class GroupedEpisode : List<EpisodeWithEpStatus>
    {
        public GroupedEpisode(IEnumerable<EpisodeWithEpStatus> items) : base(items)
        {
        }
        public string Key { get; set; }

        // override object.Equals
        public override bool Equals(object obj)
        {
            if (obj == null || GetType() != obj.GetType())
            {
                return false;
            }

            var g = (GroupedEpisode)obj;
            return Key == g.Key &&
                   this.SequenceEqualExT(g);
        }

        // override object.GetHashCode
        public override int GetHashCode()
        {
            return base.GetHashCode();
        }
    }

    public class SimpleRate
    {
        public int Count { get; set; }
        public int Score { get; set; }
        public double Ratio { get; set; }
    }
}
