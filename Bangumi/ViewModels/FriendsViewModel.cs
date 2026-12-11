using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Threading.Tasks;

namespace Bangumi.ViewModels
{
    public sealed class FriendsViewModel : ViewModelBase
    {
        public ObservableCollection<UserFriend> Friends { get; } = new ObservableCollection<UserFriend>();
        public string FriendCountText => $"（{Friends.Count}）";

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

        public async Task LoadAsync()
        {
            if (!BangumiApi.BgmOAuth.IsLogin) return;
            IsLoading = true;
            try
            {
                var user = await BangumiApi.BgmApi.User();
                var friends = await BangumiApi.BgmApi.UserFriends(user.UserName);
                Friends.Clear();
                foreach (var friend in friends)
                    Friends.Add(friend);
                OnPropertyChanged(nameof(FriendCountText));
                Debug.WriteLine($"[Friends.Page] LOAD_SUCCESS count={Friends.Count}");
            }
            catch (System.Exception ex)
            {
                Debug.WriteLine($"[Friends.Page] LOAD_FAILED type={ex.GetType().Name}");
                throw;
            }
            finally
            {
                IsLoading = false;
            }
        }
    }
}
