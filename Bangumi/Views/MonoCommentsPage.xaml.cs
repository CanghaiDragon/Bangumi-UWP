using Bangumi.Api.Models;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class MonoCommentsPage : Page
    {
        private const int BatchSize = 20;
        private readonly ObservableCollection<MonoComment> _displayed = new ObservableCollection<MonoComment>();
        private IReadOnlyList<MonoComment> _items;

        public MonoCommentsPage() => InitializeComponent();

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _items = e.Parameter as IReadOnlyList<MonoComment>;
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

        private void MoreButton_Click(object sender, RoutedEventArgs e) => AddBatch();
    }
}
