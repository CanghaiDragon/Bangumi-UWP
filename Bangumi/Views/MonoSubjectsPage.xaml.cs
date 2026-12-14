using Bangumi.Api.Models;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Navigation;

namespace Bangumi.Views
{
    public sealed partial class MonoSubjectsPage : Page
    {
        private const int BatchSize = 20;
        private readonly ObservableCollection<MonoRelatedSubject> _displayed = new ObservableCollection<MonoRelatedSubject>();
        private IReadOnlyList<MonoRelatedSubject> _items;

        public MonoSubjectsPage() => InitializeComponent();

        protected override void OnNavigatedTo(NavigationEventArgs e)
        {
            base.OnNavigatedTo(e);
            _items = e.Parameter as IReadOnlyList<MonoRelatedSubject>;
            _displayed.Clear();
            SubjectsList.ItemsSource = _displayed;
            AddBatch();
        }

        private void AddBatch()
        {
            var end = System.Math.Min(_items?.Count ?? 0, _displayed.Count + BatchSize);
            while (_displayed.Count < end) _displayed.Add(_items[_displayed.Count]);
            MoreButton.Visibility = _items != null && _displayed.Count < _items.Count ? Visibility.Visible : Visibility.Collapsed;
        }

        private void MoreButton_Click(object sender, RoutedEventArgs e) => AddBatch();

        private void Subject_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button button && button.DataContext is MonoRelatedSubject subject && subject.Id > 0)
                MainPage.RootPage?.NavigateToEpisodePage(subject.Id.ToString(), Frame);
        }
    }
}
