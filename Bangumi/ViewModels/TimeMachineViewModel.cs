using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;

namespace Bangumi.ViewModels
{
    public sealed class TimeMachineViewModel : ViewModelBase
    {
        private static readonly string[] StatisticsTypes = { "all", "1", "2", "3", "4", "6" };
        public ObservableCollection<UserProfileStats> Statistics { get; } = new ObservableCollection<UserProfileStats>();
        public ObservableCollection<UserRatingItem> RatingDistribution { get; } = new ObservableCollection<UserRatingItem>();
        public string[] StatisticsTypeNames { get; } = new[] { "全部", "书籍", "动画", "音乐", "游戏", "三次元" };
        private readonly UserProfileStats _emptyStatistics = new UserProfileStats();

        private User _user;
        private int _currentUserId;
        public User User
        {
            get => _user;
            private set
            {
                if (!Set(ref _user, value)) return;
                OnPropertyChanged(nameof(UserTitle));
                OnPropertyChanged(nameof(UserSign));
                OnPropertyChanged(nameof(UserAvatar));
                OnPropertyChanged(nameof(IsOwnProfile));
            }
        }

        public string UserTitle => User == null ? "我的时光机" : $"{User.NickName} (@{User.UserName})";
        public string UserSign => User?.Sign ?? string.Empty;
        public string UserAvatar => User?.Avatar?.Medium ?? Constants.NoAvatarImgUri;
        public bool IsOwnProfile => User != null && User.Id == _currentUserId;

        private string _introduction = "正在加载简介…";
        public string Introduction
        {
            get => _introduction;
            private set => Set(ref _introduction, value);
        }

        private string _introductionDocument = CreateIntroductionDocument(string.Empty);
        public string IntroductionDocument
        {
            get => _introductionDocument;
            private set => Set(ref _introductionDocument, value);
        }

        private int _selectedStatisticsIndex;
        public int SelectedStatisticsIndex
        {
            get => _selectedStatisticsIndex;
            set
            {
                var index = Math.Max(0, Math.Min(StatisticsTypes.Length - 1, value));
                if (!Set(ref _selectedStatisticsIndex, index)) return;
                OnPropertyChanged(nameof(SelectedStatistics));
                UpdateRatingDistribution();
            }
        }

        public UserProfileStats SelectedStatistics =>
            Statistics.FirstOrDefault(item => item.Type == StatisticsTypes[SelectedStatisticsIndex]) ?? _emptyStatistics;

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (!Set(ref _isLoading, value)) return;
                MainPage.RootPage?.PageStatusChanged();
            }
        }

        public async Task InitializeAsync(string userId = null)
        {
            if (!BangumiApi.BgmOAuth.IsLogin) return;
            IsLoading = true;
            try
            {
                _currentUserId = BangumiApi.BgmOAuth.MyToken.UserId;
                Debug.WriteLine($"[TimeMachine] PROFILE_JSON_START target={(string.IsNullOrWhiteSpace(userId) ? "self" : "friend")}");
                User = string.IsNullOrWhiteSpace(userId)
                    ? await BangumiApi.BgmApi.User()
                    : await BangumiApi.BgmApi.User(userId);
                Debug.WriteLine($"[TimeMachine] PROFILE_JSON_SUCCESS resolved={User != null} own={IsOwnProfile}");
                Debug.WriteLine($"[TimeMachine] AVATAR_FIELDS small={DescribeAvatarSource(User?.Avatar?.Small)} medium={DescribeAvatarSource(User?.Avatar?.Medium)}");

                Debug.WriteLine("[TimeMachine] PROFILE_HTML_START");
                var profile = await BangumiApi.BgmApi.UserProfile(User.UserName);
                Introduction = string.IsNullOrWhiteSpace(profile?.Introduction)
                    ? "（没有填写简介）"
                    : profile.Introduction;
                var introMarkup = string.IsNullOrWhiteSpace(profile?.IntroductionHtml)
                    ? System.Net.WebUtility.HtmlEncode(Introduction)
                    : profile.IntroductionHtml;
                IntroductionDocument = CreateIntroductionDocument(introMarkup);
                Statistics.Clear();
                foreach (var stats in profile?.Statistics ?? Enumerable.Empty<UserProfileStats>())
                    Statistics.Add(stats);
                SelectedStatisticsIndex = 0;
                OnPropertyChanged(nameof(SelectedStatistics));
                UpdateRatingDistribution();
                Debug.WriteLine($"[TimeMachine] PROFILE_READY introChars={Introduction.Length} statsTypes={Statistics.Count}");
            }
            catch (Exception ex)
            {
                Introduction = "简介和统计信息暂时无法加载。";
                IntroductionDocument = CreateIntroductionDocument(System.Net.WebUtility.HtmlEncode(Introduction));
                Debug.WriteLine($"[TimeMachine] PROFILE_FAILED type={ex.GetType().Name}");
            }
            finally
            {
                IsLoading = false;
            }
        }

        private static string DescribeAvatarSource(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) return "missing";
            if (!Uri.TryCreate(source, UriKind.Absolute, out var uri)) return "invalid";
            if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return $"scheme={uri.Scheme}";
            return $"scheme={uri.Scheme} host={uri.Host}";
        }

        public void ResetForNewUser()
        {
            User = null;
            Introduction = "正在加载简介…";
            IntroductionDocument = CreateIntroductionDocument(string.Empty);
            Statistics.Clear();
            RatingDistribution.Clear();
        }

        private static string CreateIntroductionDocument(string markup)
        {
            return "<!doctype html><html><head><meta charset=\"utf-8\"/>" +
                "<meta http-equiv=\"Content-Security-Policy\" content=\"default-src 'none'; img-src 'none'; media-src 'none'; connect-src 'none'; frame-src 'none'; font-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'\"/>" +
                "<style>html,body{margin:0;padding:0;background:transparent;color:#202020;font-family:'Segoe UI',sans-serif;font-size:16px;line-height:1.55;word-wrap:break-word;}blockquote{margin:8px 0;padding-left:12px;border-left:3px solid #b8b8b8;}hr{border:0;border-top:1px solid #aaa;}pre{white-space:pre-wrap;}table{max-width:100%;border-collapse:collapse;}td,th{padding:3px 6px;border:1px solid #ccc;}[data-tm-spoiler]{color:#555!important;background-color:#555!important;border-radius:2px;cursor:pointer;}[data-tm-spoiler].revealed{color:#202020!important;}</style>" +
                "</head><body>" + (markup ?? string.Empty) +
                "<script>document.addEventListener('click',function(e){var n=e.target;while(n&&n!==document){if(n.hasAttribute&&n.hasAttribute('data-tm-spoiler')){n.classList.toggle('revealed');return;}n=n.parentNode;}});</script></body></html>";
        }

        private void UpdateRatingDistribution()
        {
            RatingDistribution.Clear();
            var stats = SelectedStatistics;
            var max = stats?.RatingDistribution?.Values.DefaultIfEmpty(0).Max() ?? 0;
            for (var rating = 10; rating >= 1; rating--)
            {
                var count = stats?.RatingDistribution != null && stats.RatingDistribution.TryGetValue(rating, out var value)
                    ? value
                    : 0;
                RatingDistribution.Add(new UserRatingItem(rating, count, max == 0 ? 0 : count * 100.0 / max));
            }
        }
    }

    public sealed class UserRatingItem
    {
        public int Rating { get; }
        public int Count { get; }
        public double BarValue { get; }
        public UserRatingItem(int rating, int count, double barValue)
        {
            Rating = rating;
            Count = count;
            BarValue = barValue;
        }
    }
}
