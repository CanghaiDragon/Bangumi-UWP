using Bangumi.Api.Models;
using System;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class TagIndexHtmlParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static TagIndexPageData Parse(string html)
        {
            if (string.IsNullOrWhiteSpace(html)) throw new FormatException("标签网页为空。");
            var start = Regex.Match(html, @"<div\b(?=[^>]*\bid\s*=\s*['""]tagList['""])[^>]*>", Options);
            if (!start.Success) throw new FormatException("无法识别标签列表。");
            var end = Regex.Match(html.Substring(start.Index), @"<hr\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bboard\b)[^>]*>", Options);
            if (!end.Success) throw new FormatException("标签网页不完整。");
            var list = html.Substring(start.Index, end.Index);
            var names = Regex.Matches(list, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bl\b)[^>]*>(?<v>[\s\S]*?)</a\s*>", Options);
            var counts = Regex.Matches(list, @"<small\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bgrey\b)[^>]*>(?<v>[\s\S]*?)</small\s*>", Options);
            if (names.Count != counts.Count) throw new FormatException("标签名称与数量不匹配。");
            var result = new TagIndexPageData();
            for (var i = 0; i < names.Count; i++)
            {
                var name = Clean(names[i].Groups["v"].Value);
                var count = Clean(counts[i].Groups["v"].Value).Trim('(', ')', '（', '）', ' ');
                if (string.IsNullOrWhiteSpace(name)) throw new FormatException("标签名称为空。");
                result.Items.Add(new TagIndexItem { Name = name, Count = string.IsNullOrWhiteSpace(count) ? "—" : count });
            }
            result.HasMore = result.Items.Count >= 100;
            return result;
        }

        private static string Clean(string text) => WebUtility.HtmlDecode(Regex.Replace(text ?? string.Empty, "<[^>]*>", " ")).Trim();
    }
}
