using System;
using System.Text.RegularExpressions;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Documents;
using Windows.UI.Xaml.Media;

namespace Bangumi.Controls
{
    public static class BangumiEmoji
    {
        private static readonly FontFamily EmojiFont = new FontFamily("ms-appx:///Assets/Fonts/BgmV3_1.ttf#Bgm");
        private static readonly Regex EmojiCode = new Regex(@"\(bgm(?<id>\d{1,3})\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
            "Text", typeof(string), typeof(BangumiEmoji), new PropertyMetadata(string.Empty, OnTextChanged));

        public static string GetText(DependencyObject obj) => (string)obj.GetValue(TextProperty);
        public static void SetText(DependencyObject obj, string value) => obj.SetValue(TextProperty, value);

        public static string GlyphForId(int id)
        {
            var code = id >= 1 && id <= 125 ? 0xE000 + id :
                id >= 200 && id <= 238 ? 0xE07E + id - 200 :
                id >= 500 && id <= 529 ? 0xE0A5 + id - 500 : 0;
            return code == 0 ? null : char.ConvertFromUtf32(code);
        }

        private static void OnTextChanged(DependencyObject sender, DependencyPropertyChangedEventArgs args)
        {
            var text = args.NewValue as string ?? string.Empty;
            if (sender is TextBlock block)
                SetEmojiInlines(block.Inlines, text);
            else if (sender is Hyperlink hyperlink)
                SetEmojiInlines(hyperlink.Inlines, text);
        }

        private static void SetEmojiInlines(InlineCollection inlines, string text)
        {
            inlines.Clear();
            var position = 0;
            foreach (Match match in EmojiCode.Matches(text))
            {
                if (!int.TryParse(match.Groups["id"].Value, out var id)) continue;
                var glyph = GlyphForId(id);
                if (glyph == null) continue;
                if (match.Index > position) inlines.Add(new Run { Text = text.Substring(position, match.Index - position) });
                inlines.Add(new Run { Text = glyph, FontFamily = EmojiFont });
                position = match.Index + match.Length;
            }
            if (position < text.Length) inlines.Add(new Run { Text = text.Substring(position) });
        }

        public static Button CreatePicker(TextBox input)
        {
            var button = new Button { Content = "BGM 表情", HorizontalAlignment = HorizontalAlignment.Left };
            var flyout = new Flyout();
            var position = 0;
            var selectionLength = 0;
            input.SelectionChanged += (sender, args) => { position = input.SelectionStart; selectionLength = input.SelectionLength; };
            var groups = new StackPanel { Spacing = 8 };
            AddGroup(groups, "小电视", 1, 125, input, flyout, () => (position, selectionLength));
            AddGroup(groups, "小电视 · 其他", 200, 238, input, flyout, () => (position, selectionLength));
            AddGroup(groups, "小电视 · 动态", 500, 529, input, flyout, () => (position, selectionLength));
            flyout.Content = new ScrollViewer { Content = groups, Width = 320, MaxHeight = 240,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            button.Click += (sender, args) => { position = input.SelectionStart; selectionLength = input.SelectionLength; flyout.ShowAt(button); };
            return button;
        }

        private static void AddGroup(Panel panel, string title, int first, int last, TextBox input, Flyout flyout, Func<(int Start, int Length)> selection)
        {
            panel.Children.Add(new TextBlock { Text = title, Margin = new Thickness(4, 4, 4, 0) });
            var grid = new Grid();
            const int columns = 8;
            for (var i = 0; i < columns; i++) grid.ColumnDefinitions.Add(new ColumnDefinition());
            for (var i = 0; i <= (last - first) / columns; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            for (var id = first; id <= last; id++)
            {
                var emojiId = id;
                var emoji = new Button { Content = new TextBlock { Text = GlyphForId(id), FontFamily = EmojiFont, FontSize = 25 },
                    MinWidth = 0, MinHeight = 0, Padding = new Thickness(4), Background = new SolidColorBrush(Windows.UI.Colors.Transparent) };
                ToolTipService.SetToolTip(emoji, "(bgm" + id + ")");
                Grid.SetColumn(emoji, (id - first) % columns);
                Grid.SetRow(emoji, (id - first) / columns);
                emoji.Click += (sender, args) =>
                {
                    var selected = selection();
                    var start = Math.Max(0, Math.Min(selected.Start, input.Text.Length));
                    var length = Math.Max(0, Math.Min(selected.Length, input.Text.Length - start));
                    var code = "(bgm" + emojiId + ")";
                    input.Text = input.Text.Remove(start, length).Insert(start, code);
                    input.Focus(FocusState.Programmatic);
                    input.SelectionStart = start + code.Length;
                    input.SelectionLength = 0;
                    flyout.Hide();
                };
                grid.Children.Add(emoji);
            }
            panel.Children.Add(grid);
        }
    }
}
