using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace Bangumi.Networking
{
    internal sealed class RadioMeta
    {
        public int Count { get; set; }
        public string ClearUrl { get; set; }
    }

    internal sealed class RadioItem
    {
        public string Text { get; set; }
        public string Url { get; set; }
        public string UserName { get; set; }
        public string UserId { get; set; }
        public bool IsFriendRequest { get; set; }
    }

    internal static class RadioNotificationService
    {
        private static readonly Uri Host = new Uri("https://bgm.tv/");

        private static async Task<string> GetAsync(Uri uri, string accept, bool allowRedirect = false)
        {
            if (uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, Host.Host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort)
                throw new InvalidOperationException("提醒链接无效。");
            var response = await MainPage.SendBangumiAuthenticatedPageWithSelectedTransportAsync(uri, "GET",
                new Dictionary<string, string> { ["Accept"] = accept }, null);
            if (response == null || response.StatusCode < 200 || (response.StatusCode >= 300 && !(allowRedirect && response.StatusCode < 400)))
                throw new InvalidOperationException("获取提醒失败，请检查网站登录状态和网络连接。" );
            return Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
        }

        public static async Task<RadioMeta> GetMetaAsync()
        {
            var json = await GetAsync(new Uri(Host, "json/notify"), "application/json");
            using (var doc = JsonDocument.Parse(json))
            {
                if (!doc.RootElement.TryGetProperty("notify_count", out var count) || !count.TryGetInt32(out var number))
                    throw new InvalidOperationException("无法读取提醒数量，请重新登录网站。" );
                var clear = doc.RootElement.TryGetProperty("notify_ignore_url", out var url) && url.ValueKind == JsonValueKind.String
                    ? url.GetString() : null;
                return new RadioMeta { Count = Math.Max(0, number), ClearUrl = clear };
            }
        }

        public static async Task<List<RadioItem>> GetItemsAsync()
        {
            var html = await GetAsync(new Uri(Host, "notify/all"), "text/html,application/xhtml+xml");
            if (!Regex.IsMatch(html, @"\bid\s*=\s*['""]comment_list['""]", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("提醒页面格式无法识别，网站会话可能已失效。" );
            var items = new List<RadioItem>();
            var starts = Regex.Matches(html, @"<div\b[^>]*\bclass\s*=\s*['""][^'""]*\btml_item\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
            foreach (Match start in starts)
            {
                var end = FindDivEnd(html, start.Index);
                if (end <= start.Index) continue;
                var row = html.Substring(start.Index, end - start.Index);
                var content = Regex.Match(row, @"<div\b[^>]*\bclass\s*=\s*['""][^'""]*\breply_content\b[^'""]*['""][^>]*>", RegexOptions.IgnoreCase);
                var contentEnd = content.Success ? FindDivEnd(row, content.Index) : -1;
                var markup = contentEnd > content.Index ? row.Substring(content.Index, contentEnd - content.Index) : row;
                var text = WebUtility.HtmlDecode(Regex.Replace(markup, "<[^>]*>", " "));
                text = Regex.Replace(text ?? "", @"\s+", " ").Trim();
                var user = Regex.Match(row, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bl\b[^'""]*['""])[^>]*>(?<name>[\s\S]*?)</a\s*>", RegexOptions.IgnoreCase);
                var name = WebUtility.HtmlDecode(Regex.Replace(user.Groups["name"].Value, "<[^>]*>", " ")).Trim();
                if (!string.IsNullOrWhiteSpace(name) && !text.Contains(name)) text = name + "：" + text;
                var anchor = Regex.Match(row, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bnt_link\b[^'""]*['""])[^>]*>", RegexOptions.IgnoreCase);
                var href = anchor.Success ? Regex.Match(anchor.Value, @"\bhref\s*=\s*['""](?<v>[^'""]+)['""]", RegexOptions.IgnoreCase).Groups["v"].Value : "";
                var userHref = user.Success ? Regex.Match(user.Value, @"\bhref\s*=\s*['""](?<v>[^'""]+)['""]", RegexOptions.IgnoreCase).Groups["v"].Value : "";
                var userUri = SafeTarget(WebUtility.HtmlDecode(userHref));
                var userPath = userUri == null ? Match.Empty : Regex.Match(userUri.AbsolutePath, @"^/user/(?<id>[^/]+)/?$", RegexOptions.IgnoreCase);
                var userId = userPath.Success ? Uri.UnescapeDataString(userPath.Groups["id"].Value) : null;
                if (!string.IsNullOrWhiteSpace(text)) items.Add(new RadioItem
                {
                    Text = text,
                    Url = WebUtility.HtmlDecode(href),
                    UserName = name,
                    UserId = userId,
                    IsFriendRequest = text.Contains("请求与你成为好友")
                });
            }
            return items;
        }

        public static async Task<HashSet<string>> GetCurrentFriendIdsAsync()
        {
            var current = await Bangumi.Api.BangumiApi.BgmApi.User();
            if (current == null || string.IsNullOrWhiteSpace(current.UserName))
                throw new InvalidOperationException("无法确定当前账号。 ");
            var uri = new Uri(Host, "user/" + Uri.EscapeDataString(current.UserName) + "/friends");
            var html = await GetAsync(uri, "text/html,application/xhtml+xml");
            if (!Regex.IsMatch(html, @"\bid\s*=\s*['""]columnUserSingle['""]", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("无法读取好友列表，请检查网站登录状态。 ");
            var friends = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { current.UserName, current.Id.ToString() };
            var rows = Regex.Matches(html, @"<li\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\buser\b[^'""]*['""])[^>]*>[\s\S]*?</li\s*>", RegexOptions.IgnoreCase);
            foreach (Match row in rows)
            {
                var avatar = Regex.Match(row.Value, @"<a\b(?=[^>]*\bclass\s*=\s*['""][^'""]*\bavatar\b[^'""]*['""])[^>]*>", RegexOptions.IgnoreCase);
                var href = avatar.Success ? Regex.Match(avatar.Value, @"\bhref\s*=\s*['""](?<v>[^'""]+)['""]", RegexOptions.IgnoreCase).Groups["v"].Value : "";
                var friendUri = SafeTarget(WebUtility.HtmlDecode(href));
                var match = friendUri == null ? Match.Empty : Regex.Match(friendUri.AbsolutePath, @"^/user/(?<id>[^/]+)/?$", RegexOptions.IgnoreCase);
                if (!match.Success) throw new InvalidOperationException("好友列表格式无法识别，请稍后重试。 ");
                friends.Add(Uri.UnescapeDataString(match.Groups["id"].Value));
            }
            return friends;
        }

        public static async Task<bool> IsCurrentFriendAsync(string userId, HashSet<string> friends)
        {
            if (friends == null || string.IsNullOrWhiteSpace(userId))
                throw new InvalidOperationException("无法确认好友关系。 ");
            if (friends.Contains(userId)) return true;
            var user = await Bangumi.Api.BangumiApi.BgmApi.User(userId);
            if (user == null || user.Id <= 0 || string.IsNullOrWhiteSpace(user.UserName))
                throw new InvalidOperationException("无法确认申请人的账号。 ");
            return friends.Contains(user.UserName) || friends.Contains(user.Id.ToString());
        }

        public static async Task ConnectUserAsync(string userId)
        {
            if (string.IsNullOrWhiteSpace(userId)) throw new InvalidOperationException("无法确定目标用户的账号。 ");
            var target = await Bangumi.Api.BangumiApi.BgmApi.User(userId);
            var current = await Bangumi.Api.BangumiApi.BgmApi.User();
            if (target == null || target.Id <= 0 || current == null || current.Id <= 0)
                throw new InvalidOperationException("无法确认目标用户的账号，请重试。 ");
            if (target.Id == current.Id) throw new InvalidOperationException("不能添加自己为好友。 ");
            var html = await GetAsync(new Uri(Host, "timeline?type=say"), "text/html,application/xhtml+xml");
            var hash = string.Empty;
            foreach (Match input in Regex.Matches(html, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (!Regex.IsMatch(input.Value, @"\bname\s*=\s*['""]formhash['""]", RegexOptions.IgnoreCase)) continue;
                var value = Regex.Match(input.Value, @"\bvalue\s*=\s*(['""])(.*?)\1", RegexOptions.IgnoreCase);
                if (value.Success) { hash = WebUtility.HtmlDecode(value.Groups[2].Value); break; }
            }
            if (string.IsNullOrWhiteSpace(hash)) throw new InvalidOperationException("网页未提供操作凭证，请重新登录。 ");
            var uri = new Uri(Host, "connect/" + target.Id + "?gh=" + Uri.EscapeDataString(hash) + "&ajax=1");
            var response = await MainPage.SendBangumiAuthenticatedPageWithSelectedTransportAsync(uri, "GET",
                new Dictionary<string, string> { ["Accept"] = "application/json, text/javascript, */*; q=0.01", ["Referer"] = "https://bgm.tv/notify/all", ["X-Requested-With"] = "XMLHttpRequest" }, null);
            if (response == null || response.StatusCode < 200 || response.StatusCode >= 300)
                throw new InvalidOperationException("添加好友失败，请稍后重试。 ");
            using (var json = JsonDocument.Parse(Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>())))
            {
                if (!json.RootElement.TryGetProperty("status", out var status) || status.ValueKind != JsonValueKind.String || status.GetString() != "ok")
                    throw new InvalidOperationException("网站未确认添加好友，请稍后重试。 ");
            }
        }

        private static int FindDivEnd(string html, int start)
        {
            var depth = 0;
            foreach (Match tag in Regex.Matches(html.Substring(start), @"</?div\b[^>]*>", RegexOptions.IgnoreCase))
            {
                if (tag.Value.StartsWith("</", StringComparison.Ordinal)) depth--; else depth++;
                if (depth == 0) return start + tag.Index + tag.Length;
            }
            return -1;
        }

        public static async Task ClearAsync(string url)
        {
            if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(Host, url, out var uri) ||
                uri.Scheme != Uri.UriSchemeHttps || !string.Equals(uri.Host, Host.Host, StringComparison.OrdinalIgnoreCase) || !uri.IsDefaultPort)
                throw new InvalidOperationException("网站未提供有效的已读链接。" );
            await GetAsync(uri, "text/html,application/xhtml+xml", true);
        }

        public static Uri SafeTarget(string value)
        {
            if (string.IsNullOrWhiteSpace(value) || !Uri.TryCreate(Host, value, out var uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                !(string.Equals(uri.Host, "bgm.tv", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Host, "bangumi.tv", StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(uri.Host, "chii.in", StringComparison.OrdinalIgnoreCase))) return null;
            return uri;
        }
    }
}
