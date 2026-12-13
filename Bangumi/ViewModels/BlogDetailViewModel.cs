using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Networking;
using System.Threading.Tasks;

namespace Bangumi.ViewModels
{
    public sealed class BlogDetailViewModel : ViewModelBase
    {
        private UserBlogDetail _blog;
        private bool _isLoading;
        private bool _isActionRunning;
        public UserBlogDetail Blog
        {
            get => _blog;
            private set
            {
                if (!Set(ref _blog, value)) return;
                OnPropertyChanged(nameof(HasRelatedSubjects));
                OnPropertyChanged(nameof(HasReplies));
                OnPropertyChanged(nameof(CanSubmit));
            }
        }
        public bool HasRelatedSubjects => Blog?.RelatedSubjects?.Count > 0;
        public bool HasReplies => Blog?.Replies?.Count > 0;
        public bool CanSubmit => Blog?.CanInteract == true && !IsActionRunning && !IsLoading;
        public bool IsLoading
        {
            get => _isLoading;
            private set
            {
                if (!Set(ref _isLoading, value)) return;
                OnPropertyChanged(nameof(CanSubmit));
                MainPage.RootPage?.PageStatusChanged();
            }
        }
        public bool IsActionRunning
        {
            get => _isActionRunning;
            private set
            {
                if (!Set(ref _isActionRunning, value)) return;
                OnPropertyChanged(nameof(CanSubmit));
            }
        }

        public async Task LoadAsync(int blogId)
        {
            IsLoading = true;
            try
            {
                await LoadCoreAsync(blogId);
            }
            finally { IsLoading = false; }
        }

        public async Task ReplyAsync(string content)
        {
            if (Blog == null) throw new System.InvalidOperationException("日志尚未加载。");
            await RunActionAsync(async () =>
            {
                await BangumiApi.BgmApi.ReplyToBlog(Blog.Id, content, Blog.FormHash);
                await LoadCoreAsync(Blog.Id);
            });
        }

        public async Task LikeReplyAsync(string floorId, string value)
        {
            if (Blog == null) throw new System.InvalidOperationException("日志尚未加载。");
            await RunActionAsync(async () =>
            {
                await BangumiApi.BgmApi.LikeBlogReply(Blog.Id, floorId, value, Blog.FormHash);
                await LoadCoreAsync(Blog.Id);
            });
        }

        private async Task LoadCoreAsync(int blogId)
        {
            await BangumiWebSession.Current.LoadAsync();
            Blog = await BangumiApi.BgmApi.UserBlog(blogId, BangumiWebSession.Current.IsLoggedIn);
        }

        private async Task RunActionAsync(System.Func<Task> action)
        {
            if (IsActionRunning) return;
            IsActionRunning = true;
            try { await action(); }
            finally { IsActionRunning = false; }
        }
    }
}
