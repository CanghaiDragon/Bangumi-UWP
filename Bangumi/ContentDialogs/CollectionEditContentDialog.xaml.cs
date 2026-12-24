using Bangumi.Api.Models;
using Bangumi.ViewModels;
using System.ComponentModel;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Popups;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“内容对话框”项模板

namespace Bangumi.ContentDialogs
{
    public sealed partial class CollectionEditContentDialog : ContentDialog, INotifyPropertyChanged
    {
        #region INotifyPropertyChanged
        public event PropertyChangedEventHandler PropertyChanged;
        /// <summary>
        /// 属性变更通知
        /// </summary>
        /// <param name="propertyName">属性名</param>
        private void OnPropertyChanged([System.Runtime.CompilerServices.CallerMemberName] string propertyName = null) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

        /// <summary>
        /// 检查属性值是否相同。
        /// 仅在不同时设置属性值。
        /// </summary>
        /// <typeparam name="T">属性类型。</typeparam>
        /// <param name="storage">可读写的属性。</param>
        /// <param name="value">属性值。</param>
        /// <param name="propertyName">属性名。可被支持 CallerMemberName 的编译器自动提供。</param>
        /// <returns>值改变则返回 true，未改变返回 false。</returns>
        private bool Set<T>(ref T storage, T value,
            [System.Runtime.CompilerServices.CallerMemberName] string propertyName = null)
        {
            if (Equals(storage, value))
            {
                return false;
            }

            storage = value;
            OnPropertyChanged(propertyName);
            return true;
        }
        #endregion

        private bool _isLoading = true;
        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                if (Set(ref _isLoading, value))
                {
                    OnPropertyChanged(nameof(CanSubmit));
                }
            }
        }

        private string _tagsText = string.Empty;
        public string TagsText
        {
            get => _tagsText;
            set
            {
                if (Set(ref _tagsText, value ?? string.Empty))
                {
                    OnPropertyChanged(nameof(Tags));
                    OnPropertyChanged(nameof(TagValidationMessage));
                    OnPropertyChanged(nameof(CanSubmit));
                }
            }
        }

        public List<string> Tags => ParseTags(TagsText);
        private bool _statusLoadFailed;
        public bool CanSubmit => !IsLoading && !_statusLoadFailed && Tags.Count <= 10;
        public string TagValidationMessage => Tags.Count > 10 ? "最多只能添加10个标签。" : string.Empty;
        private string _userTagsStatus = string.Empty;
        public string UserTagsStatus
        {
            get => _userTagsStatus;
            private set => Set(ref _userTagsStatus, value);
        }
        public ObservableCollection<SubjectTag> CommonTags { get; } = new ObservableCollection<SubjectTag>();
        public ObservableCollection<SubjectTag> MyTags { get; } = new ObservableCollection<SubjectTag>();

        private int _rate;
        public int Rate
        {
            get => _rate;
            private set
            {
                Set(ref _rate, value);
            }
        }

        private string _comment;
        public string Comment
        {
            get => _comment;
            private set
            {
                Set(ref _comment, value);
            }
        }

        private bool _privacy;
        public bool Privacy
        {
            get => _privacy;
            private set
            {
                Set(ref _privacy, value);
            }
        }

        public CollectionStatusType? CollectionStatus { get; private set; }
        public bool WasDeleted { get; private set; }
        private readonly string SubjectId;
        private readonly Task<CollectionStatusE> SubjectStatusTask;
        private readonly Func<Task<List<SubjectTag>>> CommonTagsProvider;
        private readonly Func<Task<List<SubjectTag>>> UserTagsProvider;
        private readonly bool ShouldFetchCommonTags;

        public CollectionEditContentDialog(
            SubjectType subjectType,
            string subjectId,
            Task<CollectionStatusE> subjectStatusTask,
            IEnumerable<SubjectTag> commonTags = null,
            Func<Task<List<SubjectTag>>> commonTagsProvider = null,
            Func<Task<List<SubjectTag>>> userTagsProvider = null)
        {
            ShouldFetchCommonTags = commonTags == null;
            foreach (var tag in (commonTags ?? Enumerable.Empty<SubjectTag>())
                .Where(tag => tag != null && !string.IsNullOrWhiteSpace(tag.Name))
                .GroupBy(tag => tag.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(15))
            {
                CommonTags.Add(tag);
            }
            this.InitializeComponent();
            Bangumi.Views.TimelineDialogStyle.Apply(this);
            switch (subjectType)
            {
                case SubjectType.Book:
                    WishRadio.Content = "想读";
                    CollectRadio.Content = "读过";
                    DoRadio.Content = "在读";
                    break;
                case SubjectType.Music:
                    WishRadio.Content = "想听";
                    CollectRadio.Content = "听过";
                    DoRadio.Content = "在听";
                    break;
                case SubjectType.Game:
                    WishRadio.Content = "想玩";
                    CollectRadio.Content = "玩过";
                    DoRadio.Content = "在玩";
                    break;
                default:
                    WishRadio.Content = "想看";
                    CollectRadio.Content = "看过";
                    DoRadio.Content = "在看";
                    break;
            }
            SubjectStatusTask = subjectStatusTask;
            SubjectId = subjectId;
            CommonTagsProvider = commonTagsProvider;
            UserTagsProvider = userTagsProvider;
        }

        private void StatusRadioButton_Checked(object sender, RoutedEventArgs e)
        {
            CollectionStatus = CollectionStatusTypeExtension.FromValue(((RadioButton)sender).Tag.ToString());
        }

        private async void ContentDialog_Loaded(object sender, RoutedEventArgs e)
        {
            CollectionStatusE subjectStatus;
            try
            {
                subjectStatus = (await SubjectStatusTask) ?? new CollectionStatusE
                {
                    Tags = new List<string>()
                };
            }
            catch (Exception ex)
            {
                _statusLoadFailed = true;
                DeleteStatusText.Text = "收藏状态读取失败，请关闭后重试。";
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Collection.Dialog] STATUS_LOAD_FAILED type={ex.GetType().Name}");
                IsLoading = false;
                return;
            }
            CollectionStatus = subjectStatus.Status?.Id;
            DeleteCollectionButton.Visibility = CollectionStatus.HasValue
                ? Visibility.Visible
                : Visibility.Collapsed;
            Rate = subjectStatus.Rating;
            Comment = subjectStatus.Comment;
            Privacy = subjectStatus.Private == 1;
            var selectedTags = subjectStatus.Tags ?? new List<string>();
            TagsText = string.Join(" ", selectedTags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Distinct(StringComparer.OrdinalIgnoreCase));

            if (ShouldFetchCommonTags && CommonTagsProvider != null)
            {
                try
                {
                    AddSuggestions(CommonTags, await CommonTagsProvider(), 15);
                }
                catch (Exception ex)
                {
                    Bangumi.Api.Common.DebugOutput.WriteLine(
                        $"[Collection.Tags] UI_LOAD_FAILED type={ex.GetType().Name}");
                }
            }

            if (CollectionStatus != null)
            {
                var selectedStatus = StatusPanel.Children.Cast<RadioButton>()
                    .FirstOrDefault(c => c?.Tag?.ToString() == CollectionStatus?.GetValue());
                if (selectedStatus != null) selectedStatus.IsChecked = true;
            }

            IsLoading = false;
            if (UserTagsProvider != null)
            {
                UserTagsStatus = "正在读取账号历史标签…";
                _ = LoadUserTagsAsync();
            }
        }

        private async Task LoadUserTagsAsync()
        {
            try
            {
                AddSuggestions(MyTags, await UserTagsProvider(), 15);
                UserTagsStatus = MyTags.Count == 0 ? "历史收藏中暂无标签" : string.Empty;
            }
            catch (Exception ex)
            {
                UserTagsStatus = ex is InvalidOperationException && ex.Message.IndexOf("探测页", StringComparison.Ordinal) >= 0
                    ? ex.Message
                    : "历史标签暂时无法获取";
                Bangumi.Api.Common.DebugOutput.WriteLine(
                    $"[Collection.MyTags] UI_LOAD_FAILED type={ex.GetType().Name}");
            }
        }

        private static void AddSuggestions(
            ObservableCollection<SubjectTag> target,
            IEnumerable<SubjectTag> suggestions,
            int limit)
        {
            target.Clear();
            foreach (var tag in (suggestions ?? Enumerable.Empty<SubjectTag>())
                .Where(item => item != null && !string.IsNullOrWhiteSpace(item.Name))
                .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.First())
                .Take(limit))
            {
                target.Add(tag);
            }
        }

        private void SuggestedTag_Click(object sender, RoutedEventArgs e)
        {
            if (!(sender is Button button) || !(button.Tag is string tag) || string.IsNullOrWhiteSpace(tag))
            {
                return;
            }

            var tags = Tags;
            var index = tags.FindIndex(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                tags.RemoveAt(index);
            }
            else
            {
                tags.Add(tag);
            }

            TagsText = string.Join(" ", tags);
        }

        private async void DeleteCollectionButton_Click(object sender, RoutedEventArgs e)
        {
            var confirmation = new MessageDialog("确定要将此条目从你的收藏中删除吗？", "删除收藏");
            confirmation.Commands.Add(new UICommand("删除"));
            confirmation.Commands.Add(new UICommand("取消"));
            confirmation.DefaultCommandIndex = 1;
            confirmation.CancelCommandIndex = 1;
            var result = await confirmation.ShowAsync();
            if (result == null || result.Label != "删除") return;

            IsLoading = true;
            DeleteStatusText.Text = string.Empty;
            try
            {
                if (string.IsNullOrWhiteSpace(SubjectId))
                    throw new InvalidOperationException("无法确定该条目的 ID，请关闭后重试。");

                await Bangumi.Api.BangumiApi.BgmApi.DeleteStatus(SubjectId);
                WasDeleted = true;
                CollectionStatus = null;
                Hide();
            }
            catch (Exception ex)
            {
                DeleteStatusText.Text = "删除失败：" + ex.Message;
            }
            finally
            {
                IsLoading = false;
            }
        }

        private static List<string> ParseTags(string value)
        {
            return (value ?? string.Empty)
                .Split(new[] { ' ', '\t', '\r', '\n', ',', '，' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(tag => tag.Trim())
                .Where(tag => tag.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}
