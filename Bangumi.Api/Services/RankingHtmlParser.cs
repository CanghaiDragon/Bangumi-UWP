using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class RankingHtmlParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static RankingPageData Parse(string html, int page)
        {
            if (string.IsNullOrWhiteSpace(html)) throw new FormatException("排行榜网页为空。");
            var start = Regex.Match(html, @"<ul\b(?=[^>]*\bid\s*=\s*['""]browserItemList['""])[^>]*>", Options);
            if (!start.Success) throw new FormatException("无法识别排行榜网页。");
            var end = Regex.Match(html.Substring(start.Index), @"<div\b(?=[^>]*\bid\s*=\s*['""]columnSubjectBrowserB['""])[^>]*>", Options);
            if (!end.Success) throw new FormatException("排行榜网页不完整。");
            var list = html.Substring(start.Index, end.Index);
            var rows = Regex.Matches(list, @"<li\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bitem\b)[^>]*>", Options);
            var result = new RankingPageData();
            var ids = new HashSet<int>();
            for (var i = 0; i < rows.Count; i++)
            {
                var row = list.Substring(rows[i].Index, (i + 1 < rows.Count ? rows[i + 1].Index : list.Length) - rows[i].Index);
                var heading = Regex.Match(row, @"<h3\b[^>]*>(?<v>[\s\S]*?)</h3\s*>", Options).Groups["v"].Value;
                var title = Regex.Match(heading, @"<a\b(?=[^>]*\bhref\s*=\s*['""](?:https?://(?:bgm\.tv|bangumi\.tv|chii\.in))?/subject/(?<id>\d+)(?:[/?#][^'""]*)?['""])[^>]*>(?<v>[\s\S]*?)</a\s*>", Options);
                if (!int.TryParse(title.Groups["id"].Value, out var id) || id <= 0 || !ids.Add(id))
                    throw new FormatException("排行榜条目无效或重复。");
                var name = Clean(title.Groups["v"].Value);
                if (string.IsNullOrWhiteSpace(name)) throw new FormatException("排行榜条目缺少名称。");
                var image = Regex.Match(row, @"<img\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bcover\b)(?=[^>]*\bsrc\s*=\s*['""](?<v>[^'""]+)['""])[^>]*>", Options).Groups["v"].Value;
                UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(image), out var imageUrl);
                result.Items.Add(new RankingItem
                {
                    Id = id, Name = name, OriginalName = ClassText(heading, "grey"), Image = imageUrl,
                    Rank = ClassText(row, "rank"), Score = ClassText(row, "fade"),
                    RatingCount = ClassText(row, "tip_j"), Description = ClassText(row, "info")
                });
            }
            result.HasMore = Regex.IsMatch(WebUtility.HtmlDecode(html), @"[?&]page=" + (page + 1) + @"(?:[&'""#]|$)", Options);
            return result;
        }

        private static string ClassText(string html, string name)
        {
            var match = Regex.Match(html, @"<(?<tag>\w+)\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\b" + Regex.Escape(name) + @"\b)[^>]*>(?<v>[\s\S]*?)</\k<tag>\s*>", Options);
            return Clean(match.Groups["v"].Value);
        }

        private static string Clean(string value) => Regex.Replace(WebUtility.HtmlDecode(Regex.Replace(value ?? string.Empty, "<[^>]*>", " ")), @"\s+", " ").Trim();
    }
}
