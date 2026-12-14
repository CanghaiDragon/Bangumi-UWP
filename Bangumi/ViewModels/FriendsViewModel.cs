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
        private string _userName;
        private int _loadGeneration;
        public string Title => string.IsNullOrWhiteSpace(_userName) ? "好友" : $"{_userName} 的好友";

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

        public void ResetForUser(string userName)
        {
            _loadGeneration++;
            _userName = userName;
            IsLoading = false;
            Friends.Clear();
            OnPropertyChanged(nameof(FriendCountText));
            OnPropertyChanged(nameof(Title));
        }

        public async Task LoadAsync(string userName)
        {
            if (!BangumiApi.BgmOAuth.IsLogin) return;
            var generation = ++_loadGeneration;
            IsLoading = true;
            try
            {
                if (string.IsNullOrWhiteSpace(userName))
                    userName = (await BangumiApi.BgmApi.User()).UserName;
                if (generation != _loadGeneration) return;
                var friends = await BangumiApi.BgmApi.UserFriends(userName);
                if (generation != _loadGeneration) return;
                Friends.Clear();
                foreach (var friend in friends)
                    Friends.Add(friend);
                OnPropertyChanged(nameof(FriendCountText));
            }
            catch (System.Exception) when (generation != _loadGeneration)
            {
                // A newer navigation or refresh owns the page now.
            }
            finally
            {
                if (generation == _loadGeneration) IsLoading = false;
            }
        }
    }
}
