using Bangumi.Api.Models;
using Bangumi.Api;
using Bangumi.Controls;
using Bangumi.Helper;
using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed class MonoCommentsPageArgs
    {
        public IReadOnlyList<MonoComment> Items { get; set; }
        public int Id { get; set; }
        public bool IsCharacter { get; set; }
    }

    internal static class MonoCommentActions
    {
        private static bool _running;
        public static async Task EditAsync(Page page, int id, bool isCharacter, MonoComment comment, Func<Task> refresh)
        {
            if (_running || !comment.CanManage) return;
            _running = true;
            try
            {
                var original = await BangumiApi.BgmApi.GetMonoCommentEdit(id, isCharacter, comment);
                var input = new TextBox { Text = original, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 120 };
                var content = new StackPanel { Spacing = 8 };
                content.Children.Add(input);
                content.Children.Add(BangumiEmoji.CreatePicker(input));
                var dialog = new ContentDialog { Title = "编辑评论", Content = content, PrimaryButtonText = "保存", CloseButtonText = "取消", XamlRoot = page.XamlRoot };
                TimelineDialogStyle.Apply(dialog);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary || string.IsNullOrWhiteSpace(input.Text)) return;
                await BangumiApi.BgmApi.EditMonoComment(id, isCharacter, comment, input.Text);
                await refresh();
            }
            catch (Exception ex) { NotificationHelper.Notify(ex.Message, NotifyType.Error); }
            finally { _running = false; }
        }

        public static async Task DeleteAsync(Page page, int id, bool isCharacter, MonoComment comment, Func<Task> refresh)
        {
            if (_running || !comment.CanManage) return;
            _running = true;
            try
            {
                var dialog = new ContentDialog { Title = "删除评论", Content = "确定删除这条评论吗？", PrimaryButtonText = "删除", CloseButtonText = "取消", XamlRoot = page.XamlRoot };
                TimelineDialogStyle.Apply(dialog);
                if (await dialog.ShowAsync() != ContentDialogResult.Primary) return;
                await BangumiApi.BgmApi.DeleteMonoComment(id, isCharacter, comment);
                await refresh();
            }
            catch (Exception ex) { NotificationHelper.Notify(ex.Message, NotifyType.Error); }
            finally { _running = false; }
        }
    }

    public sealed partial class MonoCommentsPage : Page
    {
        private const int BatchSize = 20;
        private readonly ObservableCollection<MonoComment> _displayed = new ObservableCollection<MonoComment>();
        private IReadOnlyList<MonoComment> _items;
        private MonoCommentsPageArgs _args;

        public MonoCommentsPage() => InitializeComponent();

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _args = e.Parameter as MonoCommentsPageArgs;
            _items = _args?.Items;
            _displayed.Clear();
            CommentsList.ItemsSource = _displayed;
            AddBatch();
        }

        private void AddBatch()
        {
            var end = System.Math.Min(_items?.Count ?? 0, _displayed.Count + BatchSize);
            while (_displayed.Count < end) _displayed.Add(_items[_displayed.Count]);
            MoreButton.Visibility = _items != null && _displayed.Count < _items.Count ? Visibility.Visible : Visibility.Collapsed;
        }

        private async Task RefreshCommentsAsync()
        {
            await Bangumi.Networking.PageLoadDeadline.RunAsync(nameof(MonoCommentsPage), async () =>
            {
                _items = await BangumiApi.BgmApi.MonoComments(_args.Id, _args.IsCharacter);
                _displayed.Clear();
                AddBatch();
            });
        }

        private async void EditComment_Click(object sender, RoutedEventArgs e)
        {
            if (_args != null && sender is Button button && button.DataContext is MonoComment comment)
                await MonoCommentActions.EditAsync(this, _args.Id, _args.IsCharacter, comment, RefreshCommentsAsync);
        }

        private async void DeleteComment_Click(object sender, RoutedEventArgs e)
        {
            if (_args != null && sender is Button button && button.DataContext is MonoComment comment)
                await MonoCommentActions.DeleteAsync(this, _args.Id, _args.IsCharacter, comment, RefreshCommentsAsync);
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e) => AddBatch();
    }
}
