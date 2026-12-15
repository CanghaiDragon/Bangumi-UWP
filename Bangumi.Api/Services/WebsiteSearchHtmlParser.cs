using Bangumi.Api.Models;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.RegularExpressions;

namespace Bangumi.Api.Services
{
    internal static class WebsiteSearchHtmlParser
    {
        private const RegexOptions Options = RegexOptions.IgnoreCase | RegexOptions.Singleline;

        public static WebsiteSearchPage Parse(string html, int page)
        {
            if (html != null && html.Contains("秒内只能进行一次搜索"))
                throw new InvalidOperationException("搜索过于频繁，请稍后重试。");
            if (string.IsNullOrWhiteSpace(html) || !Regex.IsMatch(html, @"\bid\s*=\s*['""]columnSearchB['""]", Options))
                throw new FormatException("无法识别搜索结果页面，请稍后重试。");

            var result = new WebsiteSearchPage();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rows = Regex.Matches(html, @"<div\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\blight_odd\b)[^>]*>", Options);
            for (int i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                string body = html.Substring(row.Index, (i + 1 < rows.Count ? rows[i + 1].Index : Math.Min(html.Length, row.Index + 12000)) - row.Index);
                var heading = Regex.Match(body, @"<h2\b[^>]*>(?<body>[\s\S]*?)</h2\s*>", Options);
                if (!heading.Success) continue;
                var link = Regex.Match(heading.Groups["body"].Value, @"<a\b(?=[^>]*\bhref\s*=\s*['""](?<href>[^'""]+)['""])[^>]*>(?<name>[\s\S]*?)</a\s*>", Options);
                if (!link.Success || !Uri.TryCreate(new Uri("https://bgm.tv"), WebUtility.HtmlDecode(link.Groups["href"].Value), out var uri)) continue;
                if (uri.Host != "bgm.tv" && uri.Host != "bangumi.tv" && uri.Host != "chii.in") continue;
                var path = Regex.Match(uri.AbsolutePath, @"^/(?<kind>character|person)/(?<id>\d+)/?$", Options);
                if (!path.Success) continue;
                string id = Uri.UnescapeDataString(path.Groups["id"].Value);
                string key = path.Groups["kind"].Value + ":" + id;
                if (!seen.Add(key)) continue;
                var image = Regex.Match(body, @"<img\b[^>]*\bsrc\s*=\s*['""](?<src>[^'""]+)['""]", Options);
                UserProfileHtmlParser.TryNormalizeImageUri(WebUtility.HtmlDecode(image.Groups["src"].Value), out var imageUrl);
                var detail = Regex.Match(body, @"<[^>]*class\s*=\s*['""][^'""]*\bprsn_info\b[^'""]*['""][^>]*>(?<text>[\s\S]*?)</[^>]+>", Options);
                result.Items.Add(new WebsiteSearchItem { Id = id, Name = Clean(link.Groups["name"].Value), ImageUrl = imageUrl,
                    Description = Clean(detail.Groups["text"].Value), IsCharacter = path.Groups["kind"].Value.Equals("character", StringComparison.OrdinalIgnoreCase) });
            }
            result.HasMore = result.Items.Count > 0 && Regex.IsMatch(html, @"[?&](?:amp;)?page=" + (page + 1) + @"(?:[&'""#]|$)", Options);
            return result;
        }

        private static string Clean(string html) => WebUtility.HtmlDecode(Regex.Replace(html ?? string.Empty, "<[^>]+>", string.Empty)).Trim();
    }
}
