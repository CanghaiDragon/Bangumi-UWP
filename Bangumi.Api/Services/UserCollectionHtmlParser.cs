using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class UserCollectionHtmlParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static Collection Parse(string html, SubjectType type, CollectionStatusType status)
        {
            if (string.IsNullOrWhiteSpace(html) || !Regex.IsMatch(html, @"\bid\s*=\s*['""]columnSubjectBrowserB['""]", Options))
                throw new FormatException("无法识别收藏网页，请检查登录状态。");

            int? total = null;
            foreach (Match link in Regex.Matches(html, @"<a\b(?=[^>]*\bhref\s*=\s*['""](?<href>[^'""]+)['""])[^>]*>(?<text>[\s\S]*?)</a\s*>", Options))
            {
                var href = WebUtility.HtmlDecode(link.Groups["href"].Value);
                if (!Uri.TryCreate(new Uri("https://bgm.tv/"), href, out var uri) ||
                    (uri.Host != "bgm.tv" && uri.Host != "bangumi.tv" && uri.Host != "chii.in")) continue;
                var path = uri.AbsolutePath.TrimEnd('/');
                if (!path.EndsWith("/" + status.GetValue(), StringComparison.OrdinalIgnoreCase) ||
                    !path.StartsWith("/" + type.GetValue() + "/list/", StringComparison.OrdinalIgnoreCase)) continue;
                var count = Regex.Match(Clean(link.Groups["text"].Value), @"[（(]\s*(?<count>[\d,]+)\s*[）)]");
                if (count.Success && int.TryParse(count.Groups["count"].Value.Replace(",", ""), out var value))
                {
                    total = value;
                    break;
                }
            }
            if (!total.HasValue) throw new FormatException("收藏网页缺少当前状态的数量。");

            var items = new List<SubjectBaseE>();
            var listStart = Regex.Match(html, @"<ul\b(?=[^>]*\bid\s*=\s*['""]browserItemList['""])[^>]*>", Options);
            if (!listStart.Success)
            {
                if (total.Value != 0) throw new FormatException("收藏网页缺少条目列表。");
                return new Collection { Count = 0, Items = items };
            }
            var endMarker = Regex.Match(html.Substring(listStart.Index), @"<div\b(?=[^>]*\bid\s*=\s*['""]columnSubjectBrowserB['""])[^>]*>", Options);
            if (!endMarker.Success) throw new FormatException("收藏网页列表不完整。");
            var listEnd = listStart.Index + endMarker.Index;
            var list = html.Substring(listStart.Index, listEnd - listStart.Index);
            var rows = Regex.Matches(list, @"<li\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bitem\b)[^>]*>", Options);
            var seen = new HashSet<int>();
            for (var i = 0; i < rows.Count; i++)
            {
                var end = i + 1 < rows.Count ? rows[i + 1].Index : list.Length;
                var row = list.Substring(rows[i].Index, end - rows[i].Index);
                var heading = Regex.Match(row, @"<h3\b[^>]*>(?<body>[\s\S]*?)</h3\s*>", Options).Groups["body"].Value;
                var title = Regex.Match(heading, @"<a\b(?=[^>]*\bhref\s*=\s*['""](?:https?://(?:bgm\.tv|bangumi\.tv|chii\.in))?/subject/(?<id>\d+)(?:[/?#][^'""]*)?['""])[^>]*>(?<name>[\s\S]*?)</a\s*>", Options);
                if (!int.TryParse(title.Groups["id"].Value, out var id) || id <= 0 || !seen.Add(id))
                    throw new FormatException("收藏网页中的条目无效或重复。");
                var displayName = Clean(title.Groups["name"].Value);
                if (string.IsNullOrWhiteSpace(displayName)) throw new FormatException("收藏网页缺少条目名称。");
                var originalName = Clean(Regex.Match(heading, @"<small\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bgrey\b)[^>]*>(?<v>[\s\S]*?)</small\s*>", Options).Groups["v"].Value);
                var image = Regex.Match(row, @"<img\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bcover\b)(?=[^>]*\bsrc\s*=\s*['""](?<v>[^'""]+)['""])[^>]*>", Options).Groups["v"].Value;
                UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(image), out var imageUrl);
                var scoreText = Regex.Match(row, @"\bstarlight\s+stars(?<v>\d+)\b", Options).Groups["v"].Value;
                int.TryParse(scoreText, out var score);
                var tagsText = GetClassText(row, "tip", "collectInfo");
                tagsText = Regex.Replace(tagsText, @"^标签\s*[:：]\s*", string.Empty);
                var tags = tagsText.Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).ToList();
                items.Add(new SubjectBaseE
                {
                    SubjectId = id,
                    Subject = new SubjectBase { Id = id, Type = type, Name = string.IsNullOrEmpty(originalName) ? displayName : originalName,
                        NameCn = string.IsNullOrEmpty(originalName) ? string.Empty : displayName,
                        Images = string.IsNullOrEmpty(imageUrl) ? null : new Images { Large = imageUrl, Common = imageUrl, Medium = imageUrl, Small = imageUrl, Grid = imageUrl } },
                    CollectionRating = Math.Min(10, Math.Max(0, score)),
                    CollectionUpdatedAt = GetClassText(row, "tip_j", "collectInfo"),
                    CollectionComment = GetClassText(row, "text_main_even"),
                    CollectionTags = tags, ShowCollectionDetails = true
                });
            }
            if (total.Value > 0 && items.Count == 0) throw new FormatException("收藏网页条目列表为空。");
            return new Collection { Count = total.Value, Items = items };
        }

        private static string GetClassText(string html, string className, string containerClass = null)
        {
            if (containerClass != null)
            {
                var container = Regex.Match(html, @"<[^>]+\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(containerClass) + @"\b[^'""]*['""][^>]*>(?<v>[\s\S]*?)</(?:p|div)\s*>", Options);
                if (!container.Success) return string.Empty;
                html = container.Groups["v"].Value;
            }
            var match = Regex.Match(html, @"<(?<tag>\w+)\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(className) + @"\b)[^>]*>(?<v>[\s\S]*?)</\k<tag>\s*>", Options);
            return Clean(match.Groups["v"].Value);
        }

        private static string Clean(string value) => WebUtility.HtmlDecode(Regex.Replace(value ?? string.Empty, "<[^>]*>", string.Empty)).Trim();
    }
}
