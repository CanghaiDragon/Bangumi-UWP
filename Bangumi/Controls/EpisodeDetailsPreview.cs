using Bangumi.Api;
using Bangumi.Api.Models;
using Bangumi.Common;
using Bangumi.Helper;
using Bangumi.ViewModels;
using Bangumi.Views;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading.Tasks;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Media;

namespace Bangumi.Controls
{
    public sealed class EpisodeDetailsPreview : UserControl
    {
        private readonly StackPanel _panel = new StackPanel { Margin = new Thickness(0, 8, 0, 12) };
        private EpisodeViewModel _viewModel;
        private List<SubjectRelation> _relations;
        private string _relationSubject;
        private string _loadingSubject;
        private string _relationError;
        private int _requestGeneration;
        private bool _active;
        private bool _tagsExpanded;

        public EpisodeViewModel ViewModel
        {
            get => _viewModel;
            set
            {
                if (ReferenceEquals(_viewModel, value)) return;
                if (_active && _viewModel != null) _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
                _viewModel = value;
                if (_active && _viewModel != null) _viewModel.PropertyChanged += ViewModel_PropertyChanged;
                UpdatePreview();
            }
        }

        public EpisodeDetailsPreview()
        {
            Content = _panel;
            Loaded += OnLoaded;
            Unloaded += OnUnloaded;
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (_active) return;
            _active = true;
            SettingHelper.EpisodeDetailsChanged += SettingsChanged;
            if (_viewModel != null) _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            UpdatePreview();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _active = false;
            SettingHelper.EpisodeDetailsChanged -= SettingsChanged;
            if (_viewModel != null) _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _requestGeneration++;
            _loadingSubject = null;
        }

        private void SettingsChanged(object sender, EventArgs e) => UpdatePreview();
        private void ViewModel_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(EpisodeViewModel.Detail) || e.PropertyName == nameof(EpisodeViewModel.SubjectId) ||
                e.PropertyName == nameof(EpisodeViewModel.EpisodesStatus) || e.PropertyName == nameof(EpisodeViewModel.ProgressStatus) ||
                e.PropertyName == nameof(EpisodeViewModel.CollectionLoadStatus))
                UpdatePreview();
        }

        private void UpdatePreview()
        {
            var detail = _viewModel?.Detail;
            var subjectId = _viewModel?.SubjectId;
            if (!string.Equals(_relationSubject, subjectId, StringComparison.Ordinal))
            {
                _requestGeneration++;
                _relationSubject = subjectId;
                _relations = null;
                _loadingSubject = null;
                _relationError = null;
                _tagsExpanded = false;
            }
            var tags = detail?.Tags?.Where(tag => tag != null && !string.IsNullOrWhiteSpace(tag.Name)).ToList() ?? new List<SubjectTag>();
            var enabled = SettingHelper.EpisodeShowInfo || SettingHelper.EpisodeShowSummary ||
                          SettingHelper.EpisodeShowCharacters || SettingHelper.EpisodeShowRelations;
            var showEpisodeStates = _viewModel?.SubjectType == SubjectType.Anime || _viewModel?.SubjectType == SubjectType.Real;
            _panel.Children.Clear();
            Visibility = (enabled || tags.Count > 0 || (showEpisodeStates &&
                (!string.IsNullOrWhiteSpace(_viewModel?.EpisodesStatus) || !string.IsNullOrWhiteSpace(_viewModel?.ProgressStatus) ||
                 !string.IsNullOrWhiteSpace(_viewModel?.CollectionLoadStatus)))) && detail != null && detail.SubjectId == subjectId ? Visibility.Visible : Visibility.Collapsed;
            if (!_active || Visibility != Visibility.Visible) return;

            if (showEpisodeStates && !string.IsNullOrWhiteSpace(_viewModel.EpisodesStatus))
            {
                AddText(_viewModel.EpisodesStatus);
                if (_viewModel.EpisodesFailed)
                {
                    var retry = new Button { Content = "重试章节", HorizontalAlignment = HorizontalAlignment.Left };
                    retry.Click += async (_, __) => await _viewModel.RetryEpisodesAsync();
                    _panel.Children.Add(retry);
                }
            }
            if (showEpisodeStates && !string.IsNullOrWhiteSpace(_viewModel.ProgressStatus))
            {
                AddText(_viewModel.ProgressStatus);
                if (_viewModel.ProgressFailed)
                {
                    var retry = new Button { Content = "重试章节进度", HorizontalAlignment = HorizontalAlignment.Left };
                    retry.Click += async (_, __) => await _viewModel.RetryProgressAsync();
                    _panel.Children.Add(retry);
                }
            }
            if (showEpisodeStates && !string.IsNullOrWhiteSpace(_viewModel.CollectionLoadStatus)) AddText(_viewModel.CollectionLoadStatus);
            if (tags.Count > 0) AddTags(tags);
            if (SettingHelper.EpisodeShowInfo)
            {
                AddHeading("条目信息");
                AddText(string.IsNullOrWhiteSpace(detail.Info) ? "暂无条目信息" : detail.Info);
            }
            if (SettingHelper.EpisodeShowSummary)
            {
                AddHeading("简介");
                AddText(string.IsNullOrWhiteSpace(detail.Summary) ? "暂无简介" : detail.Summary);
            }
            if (SettingHelper.EpisodeShowCharacters)
            {
                AddHeading("角色资料");
                var characters = detail.CharacterPreview ?? new List<Character>();
                var characterGrid = new ItemsStretchWrapGrid { DesiredColumnWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch };
                foreach (var character in characters)
                {
                    var localCharacter = character;
                    var subtitle = string.Join(" · ", new[] { character.RoleName, DetailViewModel.ActorListToString(character.Actors) }.Where(x => !string.IsNullOrWhiteSpace(x)));
                    AddCard(characterGrid, character.Images?.Grid, string.IsNullOrWhiteSpace(character.NameCn) ? character.Name : character.NameCn, subtitle,
                        () => NavigateToMono(localCharacter.Id), true);
                }
                if (characters.Count > 0) _panel.Children.Add(characterGrid);
                if (!string.IsNullOrWhiteSpace(detail.CharactersStatus)) AddText(detail.CharactersStatus);
                AddAllButton("查看全部角色", "characters", subjectId);
            }
            if (SettingHelper.EpisodeShowRelations)
            {
                AddHeading("关联");
                if (_relations != null)
                {
                    var relationGrid = new ItemsStretchWrapGrid { DesiredColumnWidth = 260, HorizontalAlignment = HorizontalAlignment.Stretch };
                    foreach (var relation in _relations.Take(5))
                    {
                        var localRelation = relation;
                        AddCard(relationGrid, relation.Image, relation.DisplayName, relation.Relation, () => NavigateToSubject(localRelation.Id), false);
                    }
                    if (_relations.Count > 0) _panel.Children.Add(relationGrid);
                    if (_relations.Count == 0) AddText("暂无关联条目");
                }
                else AddText(_relationError ?? "正在加载关联条目…");
                AddAllButton("查看全部关联", "relations", subjectId);
                if (_relations == null && _relationError == null && _loadingSubject != subjectId)
                    _ = LoadRelationsAsync(subjectId);
            }
        }

        private async Task LoadRelationsAsync(string subjectId)
        {
            if (string.IsNullOrWhiteSpace(subjectId)) return;
            _loadingSubject = subjectId;
            var generation = ++_requestGeneration;
            try
            {
                var items = await BangumiApi.BgmApi.SubjectRelations(subjectId);
                if (!_active || generation != _requestGeneration || _viewModel?.SubjectId != subjectId) return;
                _relations = items;
                _relationError = null;
            }
            catch (Exception ex)
            {
                if (!_active || generation != _requestGeneration || _viewModel?.SubjectId != subjectId) return;
                _relationError = "关联条目加载失败，可进入全部关联页面重试";
                Bangumi.Api.Common.DebugOutput.WriteLine("[Episode.Relations] LOAD_FAILED type=" + ex.GetType().Name);
            }
            finally
            {
                if (generation == _requestGeneration)
                {
                    _loadingSubject = null;
                    if (_active) UpdatePreview();
                }
            }
        }

        private void AddTags(List<SubjectTag> tags)
        {
            AddHeading("标签");
            var wrap = new Microsoft.Toolkit.Uwp.UI.Controls.WrapPanel { HorizontalSpacing = 6, VerticalSpacing = 6 };
            foreach (var tag in _tagsExpanded ? tags : tags.Take(12))
            {
                var name = System.Net.WebUtility.HtmlDecode(tag.Name)?.Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                var label = tag.Count > 0 ? name + "  " + tag.Count : name;
                var button = new Button { Content = label, Padding = new Thickness(8, 3, 8, 3) };
                ToolTipService.SetToolTip(button, "查看标签：" + name);
                button.Click += (sender, args) =>
                {
                    var type = _viewModel?.SubjectType;
                    var root = MainPage.RootPage;
                    if (root == null || !type.HasValue || !Enum.IsDefined(typeof(SubjectType), type.Value)) return;
                    root.NavigateToSidePage(typeof(TagSubjectsPage),
                        new TagSubjectsPageArgs { Type = type.Value, Tag = name },
                        root.IsRightContentFrame(FindFrame()));
                };
                wrap.Children.Add(button);
            }
            if (!_tagsExpanded && tags.Count > 12)
            {
                var more = new Button { Content = "展开全部", Padding = new Thickness(8, 3, 8, 3) };
                more.Click += (sender, args) => { _tagsExpanded = true; UpdatePreview(); };
                wrap.Children.Add(more);
            }
            _panel.Children.Add(wrap);
        }

        private void AddHeading(string title)
        {
            _panel.Children.Add(new TextBlock { Text = title, FontSize = 18, Margin = new Thickness(0, 12, 0, 4), Foreground = (Brush)Application.Current.Resources["BangumiPinkBrush"] });
        }

        private void AddText(string value) => _panel.Children.Add(new TextBlock { Text = value ?? string.Empty, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });

        private void AddCard(Panel target, string image, string title, string subtitle, Action click, bool isCharacter)
        {
            var row = new Grid { ColumnSpacing = 10 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new BangumiImageEx { Width = isCharacter ? 75 : 55, Height = isCharacter ? 75 : 72, Source = image, ForceSelectedTransport = true, IsCacheEnabled = true, Stretch = Stretch.UniformToFill, PlaceholderSource = new Windows.UI.Xaml.Media.Imaging.BitmapImage(new Uri(Constants.NoAvatarImgUri)) });
            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 4 };
            labels.Children.Add(new TextBlock { Text = title ?? string.Empty, TextWrapping = TextWrapping.Wrap, MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis });
            labels.Children.Add(new TextBlock { Text = subtitle ?? string.Empty, TextTrimming = TextTrimming.CharacterEllipsis, Opacity = 0.7 });
            Grid.SetColumn(labels, 1);
            row.Children.Add(labels);
            var button = new Button { Content = row, Background = new SolidColorBrush(Windows.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(5), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            button.Click += (sender, args) => click();
            target.Children.Add(button);
        }

        private void AddAllButton(string title, string section, string subjectId)
        {
            var button = new Button { Content = title, HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += (sender, args) =>
            {
                var frame = FindFrame();
                frame?.Navigate(typeof(SubjectRelatedPage), new SubjectRelatedPageArgs { SubjectId = subjectId, Section = section });
            };
            _panel.Children.Add(button);
        }

        private Frame FindFrame()
        {
            DependencyObject current = this;
            while (current != null)
            {
                if (current is Frame frame) return frame;
                current = VisualTreeHelper.GetParent(current);
            }
            return null;
        }

        private void NavigateToSubject(int id)
        {
            if (id > 0) MainPage.RootPage?.NavigateToEpisodePage(id.ToString(), FindFrame());
        }

        private void NavigateToMono(int id)
        {
            if (id > 0) FindFrame()?.Navigate(typeof(MonoDetailPage), new MonoDetailPageArgs { Id = id, IsCharacter = true });
        }
    }
}
