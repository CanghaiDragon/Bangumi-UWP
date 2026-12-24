using Bangumi.Helper;
using Bangumi.Api;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;

namespace Bangumi.Networking
{
    internal sealed class BangumiWebSessionData
    {
        public string Cookie { get; set; }
        public string UserAgent { get; set; }
    }

    /// <summary>Persists the Bangumi website session separately from the OAuth access token.</summary>
    internal sealed class BangumiWebSession
    {
        private const string SessionFileName = "BangumiWebSession.dat";
        private static readonly string[] PersistedCookieNames =
        {
            "chii_auth", "chii_cookietime", "chii_sec", "chii_sec_id", "chii_sid", "chii_theme"
        };
        private static readonly SemaphoreSlim StorageLock = new SemaphoreSlim(1, 1);

        public static BangumiWebSession Current { get; } = new BangumiWebSession();
        public bool IsLoggedIn { get; private set; }
        public string Cookie { get; private set; } = string.Empty;
        public string UserAgent { get; private set; } = string.Empty;

        private string SessionPath => Path.Combine(ApplicationData.Current.LocalFolder.Path, SessionFileName);

        public async Task LoadAsync()
        {
            await StorageLock.WaitAsync();
            try
            {
                if (!File.Exists(SessionPath))
                {
                    ResetState();
                    return;
                }
                var protectedBytes = await FileIO.ReadBufferAsync(await StorageFile.GetFileFromPathAsync(SessionPath));
                var bytes = new byte[protectedBytes.Length];
                using (var reader = Windows.Storage.Streams.DataReader.FromBuffer(protectedBytes)) reader.ReadBytes(bytes);
                var json = await EncryptionHelper.DecryptionAsync(bytes);
                var data = JsonSerializer.Deserialize<BangumiWebSessionData>(json);
                if (data == null || string.IsNullOrWhiteSpace(data.Cookie) || !HasCookie(data.Cookie, "chii_auth"))
                {
                    ResetState();
                    return;
                }
                Cookie = data.Cookie;
                UserAgent = data.UserAgent ?? string.Empty;
                IsLoggedIn = true;
            }
            catch
            {
                ResetState();
            }
            finally
            {
                StorageLock.Release();
            }
        }

        public async Task SaveAsync(string cookie, string userAgent)
        {
            if (string.IsNullOrWhiteSpace(cookie) || !HasCookie(cookie, "chii_auth"))
                throw new InvalidOperationException("The website session is missing its authentication cookie.");

            var json = JsonSerializer.Serialize(new BangumiWebSessionData { Cookie = cookie, UserAgent = userAgent ?? string.Empty });
            var protectedBytes = await EncryptionHelper.EncryptionAsync(json);
            if (protectedBytes == null || protectedBytes.Length == 0)
                throw new InvalidOperationException("The website session could not be protected for storage.");

            await StorageLock.WaitAsync();
            try
            {
                var file = await ApplicationData.Current.LocalFolder.CreateFileAsync(SessionFileName, CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteBytesAsync(file, protectedBytes);
                Cookie = cookie;
                UserAgent = userAgent ?? string.Empty;
                IsLoggedIn = true;
            }
            finally
            {
                StorageLock.Release();
            }
        }

        public async Task ClearAsync()
        {
            await StorageLock.WaitAsync();
            try
            {
                if (File.Exists(SessionPath)) File.Delete(SessionPath);
                ResetState();
            }
            finally
            {
                StorageLock.Release();
            }
        }

        public async Task UpdateFromResponseHeadersAsync(IDictionary<string, string> headers)
        {
            if (headers == null || !headers.TryGetValue("Set-Cookie", out var setCookie) || string.IsNullOrWhiteSpace(setCookie)) return;

            var cookies = ParseCookieHeader(Cookie);
            MergeSetCookie(cookies, setCookie);
            var nextCookie = string.Join("; ", cookies.Select(pair => pair.Key + "=" + pair.Value));
            if (!HasCookie(nextCookie, "chii_auth"))
            {
                await ClearAsync();
                return;
            }
            await SaveAsync(nextCookie, UserAgent);
        }

        internal static Dictionary<string, string> ParseCookieHeader(string cookieHeader)
        {
            var cookies = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var part in (cookieHeader ?? string.Empty).Split(';'))
            {
                var separator = part.IndexOf('=');
                if (separator <= 0) continue;
                var name = part.Substring(0, separator).Trim();
                if (!PersistedCookieNames.Contains(name, StringComparer.Ordinal)) continue;
                cookies[name] = part.Substring(separator + 1).Trim();
            }
            return cookies;
        }

        internal static void MergeSetCookie(Dictionary<string, string> cookies, string header)
        {
            foreach (var part in Regex.Split(header ?? string.Empty, @",\s*(?=[A-Za-z_][\w-]*=)"))
            {
                var pair = part.Split(';')[0];
                var separator = pair.IndexOf('=');
                if (separator <= 0) continue;
                var name = pair.Substring(0, separator).Trim();
                if (!PersistedCookieNames.Contains(name, StringComparer.Ordinal)) continue;
                var value = pair.Substring(separator + 1).Trim();
                if (value.Equals("delete", StringComparison.OrdinalIgnoreCase) ||
                    value.Equals("deleted", StringComparison.OrdinalIgnoreCase) || value.Length == 0)
                    cookies.Remove(name);
                else
                    cookies[name] = value;
            }
        }

        private void ResetState()
        {
            Cookie = string.Empty;
            UserAgent = string.Empty;
            IsLoggedIn = false;
        }

        private static bool HasCookie(string cookieHeader, string name) =>
            Regex.IsMatch(cookieHeader ?? string.Empty, @"(?:^|;\s*)" + Regex.Escape(name) + @"\s*=");
    }

    /// <summary>One password login attempt and its short-lived formhash/cookie state.</summary>
    internal sealed class BangumiWebLoginFlow
    {
        private const string Host = "https://bgm.tv";
        private const string BrowserUserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 Chrome/131.0.0.0 Safari/537.36";
        private static readonly string[] PersistedCookieNames =
        {
            "chii_auth", "chii_cookietime", "chii_sec", "chii_sec_id", "chii_sid", "chii_theme"
        };
        private readonly Dictionary<string, string> _cookies = new Dictionary<string, string>(StringComparer.Ordinal);
        private string _formHash = string.Empty;
        private NetworkTransportMode? _transportMode;

        public BangumiWebLoginFlow()
        {
            _cookies["chii_theme"] = "dark";
        }

        public string UserAgent => BrowserUserAgent;
        public byte[] CaptchaImage { get; private set; }
        public string DiagnosticStage { get; private set; } = "created";

        private void SetDiagnosticStage(string stage)
        {
            DiagnosticStage = stage;
            Bangumi.Api.Common.DebugOutput.WriteLine("[Bangumi.WebLogin] STAGE " + stage);
        }

        public async Task<byte[]> InitializeAsync(CancellationToken cancellationToken)
        {
            SetDiagnosticStage("prepare_settings");
            var settings = await SendAsync(new Uri(Host + "/settings?uwp_session=" + Guid.NewGuid().ToString("N")), "GET", null, null, "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(settings);

            SetDiagnosticStage("prepare_login_form");
            var login = await SendAsync(new Uri(Host + "/login?uwp_session=" + Guid.NewGuid().ToString("N")), "GET", null, null, "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(login);
            _formHash = ParseFormHash(GetBodyText(login));
            if (string.IsNullOrWhiteSpace(_formHash))
                throw new InvalidOperationException("登录页面未提供 formhash，请刷新后重试。");
            return await RefreshCaptchaAsync(cancellationToken);
        }

        public async Task<byte[]> RefreshCaptchaAsync(CancellationToken cancellationToken)
        {
            SetDiagnosticStage("captcha");
            var uri = new Uri(Host + "/signup/captcha?uwp_session=" + Guid.NewGuid().ToString("N"));
            var response = await SendAsync(uri, "GET", null, null, "image/avif,image/webp,image/apng,image/svg+xml,image/*,*/*;q=0.8", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(response);
            var body = response.Body ?? Array.Empty<byte>();
            if (response.StatusCode != 200 || !IsImage(body))
                throw new InvalidOperationException("验证码未能加载，请检查网络或稍后重试。");
            CaptchaImage = body;
            return body;
        }

        public async Task LoginAsync(string email, string password, string captcha, CancellationToken cancellationToken, Action<string> reportStage = null)
        {
            SetDiagnosticStage("login_validate");
            if (BangumiApi.BgmOAuth.IsLogin)
                throw new InvalidOperationException("当前已有 OAuth 登录。请先退出登录，再使用此方式完成网站与 API 登录，避免覆盖或混用账号。");
            if (string.IsNullOrWhiteSpace(email) || string.IsNullOrEmpty(password) || string.IsNullOrWhiteSpace(captcha))
                throw new ArgumentException("请填写账号、密码和验证码。");
            if (string.IsNullOrWhiteSpace(_formHash))
                throw new InvalidOperationException("请先获取验证码。");

            SetDiagnosticStage("load_saved_session");
            await BangumiWebSession.Current.LoadAsync();
            var previousCookie = BangumiWebSession.Current.Cookie;
            var previousUserAgent = BangumiWebSession.Current.UserAgent;
            var hadPreviousWebSession = BangumiWebSession.Current.IsLoggedIn;

            var payload = FormEncode(new Dictionary<string, string>
            {
                ["formhash"] = _formHash,
                ["referer"] = Host + "/",
                ["dreferer"] = Host + "/",
                ["email"] = email,
                ["password"] = password,
                ["captcha_challenge_field"] = captcha,
                ["loginsubmit"] = "登录"
            });
            SetDiagnosticStage("submit_login");
            var response = await SendAsync(new Uri(Host + "/FollowTheRabbit"), "POST", Encoding.UTF8.GetBytes(payload), Host + "/login", "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(response);
            if (!_cookies.ContainsKey("chii_auth"))
                throw new InvalidOperationException(GetLoginFailureMessage(GetBodyText(response)));

            SetDiagnosticStage("verify_web_session");
            var settings = await SendAsync(new Uri(Host + "/settings?uwp_verify=" + Guid.NewGuid().ToString("N")), "GET", null, Host + "/", "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(settings);
            var settingsHtml = GetBodyText(settings);
            if (settings.StatusCode < 200 || settings.StatusCode >= 300 || !Regex.IsMatch(settingsHtml, "class=[\"']logout[\"']|/logout/", RegexOptions.IgnoreCase))
                throw new InvalidOperationException("网站未确认登录状态；请检查验证码或密码后重试。");

            cancellationToken.ThrowIfCancellationRequested();
            reportStage?.Invoke("网站登录已确认，正在请求 OAuth API 授权。");
            var code = await AuthorizeOAuthAsync(cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            reportStage?.Invoke("OAuth 授权已完成，正在换取 API Token。");
            try
            {
                SetDiagnosticStage("oauth_token_exchange");
                EnsureTransportMode();
                await BangumiApi.BgmOAuth.GetToken(code);
                // The token exchange API has no cancellation support. Once it succeeds, finish
                // persisting both credentials so navigation cannot leave a half-login behind.
                EnsureTransportMode();
                SetDiagnosticStage("save_web_session");
                await BangumiWebSession.Current.SaveAsync(BuildCookieHeader(), BrowserUserAgent);
            }
            catch (Exception ex)
            {
                Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin] ROLLBACK stage={DiagnosticStage} type={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
                if (BangumiApi.BgmOAuth.IsLogin) BangumiApi.BgmOAuth.DeleteUserFiles();
                if (hadPreviousWebSession)
                    await BangumiWebSession.Current.SaveAsync(previousCookie, previousUserAgent);
                else
                    await BangumiWebSession.Current.ClearAsync();
                throw;
            }
            SetDiagnosticStage("login_complete");
            reportStage?.Invoke("网站 Cookie 和 API Token 均已加密保存。");
        }

        private async Task<string> AuthorizeOAuthAsync(CancellationToken cancellationToken)
        {
            SetDiagnosticStage("oauth_authorize_get");
            var authorizeUrl = new Uri(Bangumi.Api.Services.BgmOAuth.OAuthHOST + "/authorize?client_id=" +
                Uri.EscapeDataString(BangumiApi.BgmOAuth.ClientId) + "&response_type=code&redirect_uri=" +
                Uri.EscapeDataString(BangumiApi.BgmOAuth.RedirectUrl) + "&scope=" + Uri.EscapeDataString("read:user write:user write:collection"));
            var page = await SendAsync(authorizeUrl, "GET", null, Host + "/", "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(page);

            var code = ParseOAuthCode(GetHeader(page, "Location"));
            if (!string.IsNullOrEmpty(code)) return code;

            var formHash = ParseFormHash(GetBodyText(page));
            if (page.StatusCode < 200 || page.StatusCode >= 300 || string.IsNullOrWhiteSpace(formHash))
                throw new InvalidOperationException("OAuth 授权页未返回有效授权表单，未能获取 API 登录授权。");

            var payload = FormEncode(new Dictionary<string, string>
            {
                ["formhash"] = formHash,
                ["redirect_uri"] = string.Empty,
                ["client_id"] = BangumiApi.BgmOAuth.ClientId,
                ["submit"] = "授权"
            });
            SetDiagnosticStage("oauth_authorize_post");
            var result = await SendAsync(authorizeUrl, "POST", Encoding.UTF8.GetBytes(payload),
                authorizeUrl.AbsoluteUri, "text/html,application/xhtml+xml", cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            MergeCookies(result);

            code = ParseOAuthCode(GetHeader(result, "Location"));
            if (string.IsNullOrEmpty(code))
                throw new InvalidOperationException("OAuth 授权没有返回有效 code。请重新登录并确认授权请求已完成。");
            return code;
        }

        private static string ParseOAuthCode(string location)
        {
            if (string.IsNullOrWhiteSpace(location)) return string.Empty;
            Uri uri;
            var query = Uri.TryCreate(location, UriKind.Absolute, out uri) ? uri.Query : string.Empty;
            if (string.IsNullOrEmpty(query))
            {
                var queryIndex = location.IndexOf('?');
                var fragmentIndex = location.IndexOf('#');
                if (queryIndex >= 0)
                {
                    var endIndex = fragmentIndex > queryIndex ? fragmentIndex : location.Length;
                    query = location.Substring(queryIndex + 1, endIndex - queryIndex - 1);
                }
                else if (fragmentIndex >= 0)
                {
                    query = location.Substring(fragmentIndex + 1);
                }
            }
            if (query.StartsWith("?", StringComparison.Ordinal)) query = query.Substring(1);
            foreach (var pair in query.Split('&'))
            {
                var parts = pair.Split(new[] { '=' }, 2);
                if (parts.Length == 2 && Uri.UnescapeDataString(parts[0].Replace("+", " ")) == "code")
                    return Uri.UnescapeDataString(parts[1].Replace("+", " "));
            }
            return string.Empty;
        }

        private async Task<NetworkResponse> SendAsync(Uri uri, string method, byte[] body, string referer, string accept, CancellationToken cancellationToken)
        {
            EnsureTransportMode();
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = BrowserUserAgent,
                ["Accept"] = accept,
                ["Accept-Language"] = "zh-CN,zh;q=0.9",
                ["Sec-Fetch-Site"] = "same-origin",
                ["Sec-Fetch-Mode"] = "navigate",
                ["Sec-Fetch-Dest"] = "document",
                ["Sec-Fetch-User"] = "?1",
                ["Upgrade-Insecure-Requests"] = "1",
                ["Cookie"] = BuildCookieHeader()
            };
            if (!string.IsNullOrEmpty(referer)) headers["Referer"] = referer;
            if (string.Equals(method, "POST", StringComparison.OrdinalIgnoreCase))
            {
                headers["Origin"] = Host;
                headers["Content-Type"] = "application/x-www-form-urlencoded";
            }

            var response = await SelectedNetworkTransport.SendAsync(new NetworkRequest
            {
                Uri = uri,
                Method = method,
                Headers = headers,
                Body = body,
                Timeout = TimeSpan.FromSeconds(25),
                DiagnosticId = "web-login:" + DiagnosticStage + ":" + Guid.NewGuid().ToString("N").Substring(0, 8)
            }, cancellationToken);
            Bangumi.Api.Common.DebugOutput.WriteLine($"[Bangumi.WebLogin] RESPONSE stage={DiagnosticStage} status={response.StatusCode}");
            return response;
        }

        private void EnsureTransportMode()
        {
            var selectedMode = SelectedNetworkTransport.IsEchEnabled ? NetworkTransportMode.Ech : NetworkTransportMode.System;
            if (_transportMode.HasValue && _transportMode.Value != selectedMode)
                throw new InvalidOperationException("登录过程中网络模式发生变化。请重新获取验证码后再试。");
            _transportMode = selectedMode;
        }

        private void MergeCookies(NetworkResponse response)
        {
            var header = GetHeader(response, "Set-Cookie");
            if (string.IsNullOrWhiteSpace(header)) return;
            var parts = Regex.Split(header, @",\s*(?=[A-Za-z_][\w-]*=)");
            foreach (var part in parts)
            {
                var pair = part.Split(';')[0];
                var separator = pair.IndexOf('=');
                if (separator <= 0) continue;
                var name = pair.Substring(0, separator).Trim();
                if (!PersistedCookieNames.Contains(name, StringComparer.Ordinal)) continue;
                var value = pair.Substring(separator + 1).Trim();
                if (value.Equals("delete", StringComparison.OrdinalIgnoreCase) || value.Equals("deleted", StringComparison.OrdinalIgnoreCase) || value.Length == 0)
                    _cookies.Remove(name);
                else
                    _cookies[name] = value;
            }
        }

        private string BuildCookieHeader() => string.Join("; ", _cookies.Select(pair => pair.Key + "=" + pair.Value));

        private static string ParseFormHash(string html)
        {
            foreach (Match input in Regex.Matches(html ?? string.Empty, @"<input\b[^>]*>", RegexOptions.IgnoreCase))
            {
                var tag = input.Value;
                if (!Regex.IsMatch(tag, "\\bname\\s*=\\s*['\"]formhash['\"]", RegexOptions.IgnoreCase)) continue;
                var value = Regex.Match(tag, "\\bvalue\\s*=\\s*(['\"])(.*?)\\1", RegexOptions.IgnoreCase);
                if (value.Success) return System.Net.WebUtility.HtmlDecode(value.Groups[2].Value);
            }
            return string.Empty;
        }

        private static string GetLoginFailureMessage(string html)
        {
            if ((html ?? string.Empty).IndexOf("captcha", StringComparison.OrdinalIgnoreCase) >= 0 || (html ?? string.Empty).Contains("验证码"))
                return "网站未确认登录，可能是验证码错误或已过期；请刷新验证码后重试。";
            return "网站未确认登录，请检查账号、密码和验证码后重试。";
        }

        private static bool IsImage(byte[] body) =>
            StartsWith(body, 0x47, 0x49, 0x46, 0x38) ||
            StartsWith(body, 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A) ||
            StartsWith(body, 0xFF, 0xD8, 0xFF);

        private static bool StartsWith(byte[] data, params byte[] prefix)
        {
            if (data == null || data.Length < prefix.Length) return false;
            for (var i = 0; i < prefix.Length; i++) if (data[i] != prefix[i]) return false;
            return true;
        }

        private static string GetBodyText(NetworkResponse response) => Encoding.UTF8.GetString(response?.Body ?? Array.Empty<byte>());
        private static string GetHeader(NetworkResponse response, string name) =>
            response?.Headers != null && response.Headers.TryGetValue(name, out var value) ? value : string.Empty;

        private static string FormEncode(IDictionary<string, string> values) => string.Join("&", values.Select(pair =>
            Uri.EscapeDataString(pair.Key) + "=" + Uri.EscapeDataString(pair.Value ?? string.Empty).Replace("%20", "+")));
    }
}
