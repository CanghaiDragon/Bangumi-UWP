using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class UserProfileHtmlParser
    {
        private static readonly (string Type, string Label)[] StatisticsTypes =
        {
            ("all", "全部"), ("1", "书籍"), ("2", "动画"),
            ("3", "音乐"), ("4", "游戏"), ("6", "三次元")
        };
        private static readonly Regex MarkupToken = new Regex(
            @"<!--.*?-->|<![^>]*>|<[^>]*>|[^<]+", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        private static readonly Regex TagToken = new Regex(
            @"^<\s*(/?)\s*([A-Za-z][\w:-]*)\b([^>]*)>$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        private static readonly HashSet<string> AllowedTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "p", "div", "span", "b", "strong", "i", "em", "u", "s", "strike", "del",
            "big", "small", "font", "h1", "h2", "h3", "h4", "h5", "h6", "br", "hr",
            "blockquote", "ul", "ol", "li", "sub", "sup", "pre", "code", "table", "thead",
            "tbody", "tfoot", "tr", "td", "th"
        };
        private static readonly HashSet<string> VoidTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "br", "hr"
        };

        public static UserProfileHtml Parse(string html)
        {
            html = Regex.Replace(html ?? string.Empty, @"<(script|style)\b[^>]*>.*?</\1\s*>", string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var start = html.IndexOf("<div id=\"headerSearchWrapper", StringComparison.OrdinalIgnoreCase);
            var end = html.IndexOf("<div id=\"footer", StringComparison.OrdinalIgnoreCase);
            if (start >= 0 && end > start)
                html = html.Substring(start, end - start);
            var introHtml = ExtractElementByClass(html, "div", "bio");
            var result = new UserProfileHtml
            {
                Introduction = ToPlainText(introHtml),
                IntroductionHtml = SanitizeMarkup(introHtml)
            };

            foreach (var (type, label) in StatisticsTypes)
            {
                var block = ExtractElementById(html, "userStats_" + type);
                if (string.IsNullOrWhiteSpace(block) && type == "all")
                    block = html;

                result.Statistics.Add(ParseStats(block, type, label));
            }
            return result;
        }

        internal static string SanitizeMarkup(string html, bool preserveImageReferences = false)
        {
            if (string.IsNullOrWhiteSpace(html)) return string.Empty;

            // Drop embedded active or remote content before tokenizing the formatting fragment.
            html = Regex.Replace(html,
                @"<(script|style|iframe|object|embed|svg|math|form|video|audio|canvas)\b[^>]*>.*?</\1\s*>",
                string.Empty, RegexOptions.IgnoreCase | RegexOptions.Singleline);

            var output = new StringBuilder();
            var openTags = new List<string>();
            foreach (Match token in MarkupToken.Matches(html))
            {
                var value = token.Value;
                if (value.StartsWith("<!--", StringComparison.Ordinal) || value.StartsWith("<!", StringComparison.Ordinal))
                    continue;

                var parsed = TagToken.Match(value);
                if (!parsed.Success)
                {
                    output.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(value)));
                    continue;
                }

                var closing = parsed.Groups[1].Value.Length != 0;
                var tag = parsed.Groups[2].Value.ToLowerInvariant();
                var attributes = parsed.Groups[3].Value;
                if (tag == "img")
                {
                    if (!closing)
                    {
                        var source = Regex.Match(attributes, @"\bsrc\s*=\s*(['""])(.*?)\1",
                            RegexOptions.IgnoreCase | RegexOptions.Singleline);
                        var alt = Regex.Match(attributes, @"\balt\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                        if (preserveImageReferences && source.Success &&
                            TryNormalizeImageUri(WebUtility.HtmlDecode(source.Groups[2].Value), out var imageUri))
                        {
                            output.Append("<img data-bgm-source=\"")
                                .Append(WebUtility.HtmlEncode(imageUri))
                                .Append('"');
                            if (alt.Success)
                                output.Append(" alt=\"").Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(alt.Groups[2].Value))).Append('"');
                            output.Append(" />");
                        }
                        else if (alt.Success)
                        {
                            output.Append(WebUtility.HtmlEncode(WebUtility.HtmlDecode(alt.Groups[2].Value)));
                        }
                    }
                    continue;
                }
                // Links remain readable text; no remote navigation is exposed by the local renderer.
                if (tag == "a") tag = "span";
                if (!AllowedTags.Contains(tag)) continue;

                if (closing)
                {
                    var index = openTags.FindLastIndex(item => string.Equals(item, tag, StringComparison.OrdinalIgnoreCase));
                    if (index < 0) continue;
                    for (var i = openTags.Count - 1; i >= index; i--)
                    {
                        output.Append("</").Append(openTags[i]).Append('>');
                        openTags.RemoveAt(i);
                    }
                    continue;
                }

                output.Append('<').Append(tag);
                var safeStyle = SanitizeStyle(attributes);
                if (safeStyle.Length != 0)
                    output.Append(" style=\"").Append(WebUtility.HtmlEncode(safeStyle)).Append('"');
                if (safeStyle.Replace(" ", string.Empty).IndexOf("background-color:#555", StringComparison.OrdinalIgnoreCase) >= 0)
                    output.Append(" data-tm-spoiler=\"true\"");
                if (tag == "font")
                {
                    var size = Regex.Match(attributes, @"\bsize\s*=\s*['""]?([1-7])['""]?", RegexOptions.IgnoreCase);
                    if (size.Success)
                        output.Append(" size=\"").Append(size.Groups[1].Value).Append('"');
                    var color = Regex.Match(attributes, @"\bcolor\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase);
                    if (color.Success && IsSafeColor(color.Groups[2].Value))
                        output.Append(" color=\"").Append(WebUtility.HtmlEncode(color.Groups[2].Value)).Append('"');
                    var face = Regex.Match(attributes, @"\bface\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase);
                    if (face.Success && Regex.IsMatch(face.Groups[2].Value, @"^[A-Za-z][A-Za-z0-9 ,_-]{0,79}$"))
                        output.Append(" face=\"").Append(WebUtility.HtmlEncode(face.Groups[2].Value)).Append('"');
                }
                output.Append('>');

                if (!VoidTags.Contains(tag) && !Regex.IsMatch(attributes, @"/\s*$"))
                    openTags.Add(tag);
            }

            for (var i = openTags.Count - 1; i >= 0; i--)
                output.Append("</").Append(openTags[i]).Append('>');
            return output.ToString();
        }

        internal static bool TryNormalizeImageUri(string value, out string absoluteUri)
        {
            absoluteUri = string.Empty;
            if (string.IsNullOrWhiteSpace(value)) return false;
            value = value.Trim();
            if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;
            if (!Uri.TryCreate(new Uri("https://bgm.tv/"), value, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp) ||
                string.IsNullOrWhiteSpace(uri.Host))
                return false;
            absoluteUri = uri.Scheme == Uri.UriSchemeHttp
                ? new UriBuilder(uri) { Scheme = Uri.UriSchemeHttps, Port = -1 }.Uri.AbsoluteUri
                : uri.AbsoluteUri;
            return true;
        }

        private static string SanitizeStyle(string attributes)
        {
            var style = Regex.Match(attributes, @"\bstyle\s*=\s*(['""])(.*?)\1",
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!style.Success) return string.Empty;

            var safe = new List<string>();
            foreach (var declaration in style.Groups[2].Value.Split(';'))
            {
                var parts = declaration.Split(new[] { ':' }, 2);
                if (parts.Length != 2) continue;
                var name = parts[0].Trim().ToLowerInvariant();
                var value = parts[1].Trim();
                if (IsSafeStyle(name, value))
                    safe.Add(name + ":" + value);
            }
            return string.Join(";", safe);
        }

        private static bool IsSafeStyle(string name, string value)
        {
            if (value.Length == 0 || value.IndexOf("url", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf("expression", StringComparison.OrdinalIgnoreCase) >= 0 ||
                value.IndexOf('<') >= 0 || value.IndexOf('>') >= 0)
                return false;

            switch (name)
            {
                case "font-size":
                    var size = Regex.Match(value, @"^(\d{1,3}(?:\.\d{1,2})?)(px|pt|em|rem|%)$", RegexOptions.IgnoreCase);
                    if (!size.Success || !double.TryParse(size.Groups[1].Value, System.Globalization.NumberStyles.Number,
                        System.Globalization.CultureInfo.InvariantCulture, out var amount)) return false;
                    var unit = size.Groups[2].Value.ToLowerInvariant();
                    return unit == "px" ? amount >= 8 && amount <= 48 :
                        unit == "pt" ? amount >= 6 && amount <= 36 :
                        unit == "%" ? amount >= 50 && amount <= 300 :
                        amount >= 0.5 && amount <= 3;
                case "color":
                case "background-color":
                    return IsSafeColor(value);
                case "font-weight":
                    return Regex.IsMatch(value, @"^(normal|bold|[1-9]00)$", RegexOptions.IgnoreCase);
                case "font-style":
                    return Regex.IsMatch(value, @"^(normal|italic|oblique)$", RegexOptions.IgnoreCase);
                case "text-decoration":
                case "text-decoration-line":
                    return Regex.IsMatch(value, @"^(none|underline|line-through|overline)(\s+(underline|line-through|overline))*$", RegexOptions.IgnoreCase);
                case "text-align":
                    return Regex.IsMatch(value, @"^(left|center|right|justify)$", RegexOptions.IgnoreCase);
                case "font-family":
                    return Regex.IsMatch(value, @"^[A-Za-z][A-Za-z0-9 ,'_-]{0,79}$");
                case "visibility":
                    return Regex.IsMatch(value, @"^(visible|hidden)$", RegexOptions.IgnoreCase);
                default:
                    return false;
            }
        }

        private static bool IsSafeColor(string value) =>
            Regex.IsMatch(value ?? string.Empty, @"^(#[0-9a-f]{3,8}|[a-z]{1,20})$", RegexOptions.IgnoreCase);

        private static UserProfileStats ParseStats(string block, string type, string label)
        {
            var gridStats = ExtractElementByClass(block, "div", "gridStats");
            var numbers = ExtractTextsByClass(
                string.IsNullOrWhiteSpace(gridStats) ? block : gridStats, "num").Select(ToPlainText).ToList();
            var chart = ExtractElementByClass(block, "ul", "horizontalChart");
            var chartItems = Regex.Matches(chart, @"<li\b[^>]*>(.*?)</li>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            var distribution = new Dictionary<int, int>();
            for (var index = 0; index < 10; index++)
            {
                var rating = 10 - index;
                var count = 0;
                if (index < chartItems.Count)
                {
                    var countText = ExtractTextsByClass(chartItems[index].Groups[1].Value, "count")
                        .Select(ToPlainText).FirstOrDefault();
                    var digits = Regex.Replace(countText ?? string.Empty, @"[^0-9]", string.Empty);
                    int.TryParse(digits, out count);
                }
                distribution[rating] = count;
            }

            return new UserProfileStats
            {
                Type = type,
                Label = label,
                Total = Get(numbers, 0),
                Completed = Get(numbers, 1),
                CompletionRate = Get(numbers, 2),
                Average = Get(numbers, 3),
                StandardDeviation = Get(numbers, 4),
                Scored = Get(numbers, 5),
                RatingDistribution = distribution
            };
        }

        private static string Get(IList<string> values, int index) =>
            index >= 0 && index < values.Count ? values[index] : string.Empty;

        private static IEnumerable<string> ExtractTextsByClass(string html, string className)
        {
            var escaped = Regex.Escape(className);
            var pattern = @"<(?<tag>[A-Za-z][\w:-]*)\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" +
                escaped + @"\b[^'""]*['""])[^>]*>(?<body>.*?)</\k<tag>\s*>";
            return Regex.Matches(html ?? string.Empty, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline)
                .Cast<Match>()
                .Select(match => match.Groups["body"].Value);
        }

        private static string ExtractElementById(string html, string id)
        {
            var escaped = Regex.Escape(id);
            var pattern = @"<div\b(?=[^>]*\bid\s*=\s*['""]" + escaped + @"['""])[^>]*>";
            return ExtractBalancedDiv(html, pattern);
        }

        private static string ExtractElementByClass(string html, string tag, string className)
        {
            var escapedTag = Regex.Escape(tag);
            var escapedClass = Regex.Escape(className);
            var pattern = @"<" + escapedTag + @"\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" +
                escapedClass + @"\b[^'""]*['""])[^>]*>";
            if (string.Equals(tag, "div", StringComparison.OrdinalIgnoreCase))
                return ExtractBalancedDiv(html, pattern);

            var opening = Regex.Match(html ?? string.Empty, pattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;
            var close = Regex.Match(html, @"</" + escapedTag + @"\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, TimeSpan.FromSeconds(1));
            return close.Success && close.Index >= opening.Index + opening.Length
                ? html.Substring(opening.Index + opening.Length, close.Index - opening.Index - opening.Length)
                : string.Empty;
        }

        private static string ExtractBalancedDiv(string html, string openingPattern)
        {
            html = html ?? string.Empty;
            var opening = Regex.Match(html, openingPattern, RegexOptions.IgnoreCase | RegexOptions.Singleline);
            if (!opening.Success) return string.Empty;

            var depth = 1;
            var tags = Regex.Matches(html, @"</?div\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
            foreach (Match tag in tags.Cast<Match>().Where(match => match.Index >= opening.Index + opening.Length))
            {
                if (Regex.IsMatch(tag.Value, @"^</", RegexOptions.IgnoreCase))
                {
                    depth--;
                    if (depth == 0)
                        return html.Substring(opening.Index + opening.Length, tag.Index - opening.Index - opening.Length);
                }
                else if (!Regex.IsMatch(tag.Value, @"/\s*>$", RegexOptions.IgnoreCase))
                {
                    depth++;
                }
            }
            return string.Empty;
        }

        private static string ToPlainText(string html)
        {
            if (string.IsNullOrEmpty(html)) return string.Empty;
            var text = Regex.Replace(html, @"<(script|style)\b[^>]*>.*?</\1\s*>", string.Empty,
                RegexOptions.IgnoreCase | RegexOptions.Singleline);
            text = Regex.Replace(text, @"<\s*br\s*/?\s*>|</\s*(p|div|li|blockquote|h[1-6])\s*>", "\n",
                RegexOptions.IgnoreCase);
            text = Regex.Replace(text, @"<[^>]+>", string.Empty);
            text = WebUtility.HtmlDecode(text).Replace('\u00a0', ' ');
            text = Regex.Replace(text, @"[ \t\r\f\v]+", " ");
            text = Regex.Replace(text, @" *\n+ *", "\n");
            return text.Trim();
        }
    }
}
