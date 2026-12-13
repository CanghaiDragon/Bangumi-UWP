using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using System.Collections.ObjectModel;
using System.Threading.Tasks;

namespace Bangumi.ViewModels
{
    public sealed class MyBlogsViewModel : ViewModelBase
    {
        public ObservableCollection<UserBlogEntry> Blogs { get; } = new ObservableCollection<UserBlogEntry>();
        private bool _isLoading;
        private int _page;
        private bool _hasMore = true;
        private string _userName;
        private string _nickName;

        public string UserName
        {
            get => _userName;
            private set
            {
                if (!Set(ref _userName, value)) return;
                OnPropertyChanged(nameof(TitleText));
            }
        }
        public string NickName
        {
            get => _nickName;
            private set
            {
                if (!Set(ref _nickName, value)) return;
                OnPropertyChanged(nameof(TitleText));
            }
        }
        public string TitleText
        {
            get
            {
                var displayName = string.IsNullOrWhiteSpace(NickName) ? UserName : NickName;
                return string.IsNullOrWhiteSpace(displayName) ? "用户日志" : $"{displayName} 的日志";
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
        public bool HasMore { get => _hasMore; private set => Set(ref _hasMore, value); }
        public string CountText => Blogs.Count == 0 ? string.Empty : $"（{Blogs.Count}）";

        public void SetUser(string userName, string nickName = null)
        {
            userName = userName?.Trim();
            nickName = nickName?.Trim();
            var userChanged = !string.Equals(UserName, userName, System.StringComparison.OrdinalIgnoreCase);
            UserName = userName;
            NickName = nickName;
            if (!userChanged) return;
            _page = 0;
            HasMore = true;
            Blogs.Clear();
            OnPropertyChanged(nameof(CountText));
        }

        public async Task LoadAsync(bool refresh = false)
        {
            if (string.IsNullOrWhiteSpace(UserName) || IsLoading) return;
            IsLoading = true;
            try
            {
                if (refresh)
                {
                    _page = 0;
                    HasMore = true;
                    Blogs.Clear();
                }
                if (!HasMore) return;

                var nextPage = _page + 1;
                var entries = await BangumiApi.BgmApi.UserBlogs(UserName, nextPage);
                foreach (var entry in entries) Blogs.Add(entry);
                _page = nextPage;
                HasMore = entries.Count >= 10;
                OnPropertyChanged(nameof(CountText));
            }
            finally
            {
                IsLoading = false;
            }
        }
    }
}
