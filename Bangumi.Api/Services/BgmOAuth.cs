using Bangumi.Api.Common;
using Bangumi.Api.Exceptions;
using Bangumi.Api.Models;
using Flurl.Http;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;

namespace Bangumi.Api.Services
{
    public class BgmOAuth : IBgmOAuth
    {
        public const string OAuthHOST = "https://bgm.tv/oauth";
        public string ClientId { get; private set; }
        public string ClientSecret { get; private set; }
        public string RedirectUrl { get; private set; }

        private const int RetryCount = 5;
        private readonly string _localFolder;
        private readonly IBgmCache _bgmCache;
        private Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> _oauthTransportOverride;
        private Func<bool> _useEchForOAuth;
        private bool IsTokenChecking;

        public bool IsLogin
        {
            get => MyToken != null;
            private set
            {
                if (!value)
                {
                    MyToken = null;
                }
                else
                {
                    throw new InvalidOperationException();
                }
            }
        }

        public AccessToken MyToken { get; private set; }

        public BgmOAuth(
            string localFolder,
            IBgmCache bgmCache,
            string clientId,
            string clientSecret,
            string redirectUrl,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> oauthTransportOverride = null,
            Func<bool> useEchForOAuth = null)
        {
            _localFolder = localFolder ?? throw new ArgumentNullException(nameof(localFolder));
            _bgmCache = bgmCache ?? throw new ArgumentNullException(nameof(bgmCache));
            ClientId = clientId;
            ClientSecret = clientSecret;
            RedirectUrl = redirectUrl;
            _oauthTransportOverride = oauthTransportOverride;
            _useEchForOAuth = useEchForOAuth;

            try
            {
                Task.Run(async () =>
                {
                    MyToken = JsonSerializer.Deserialize<AccessToken>(await FileHelper.ReadAndDecryptFileAsync(AppFile.Token_data.GetFilePath(_localFolder)));
                }).Wait();
            }
            catch (Exception)
            {
                MyToken = null;
            }

            FlurlHttp
                .ConfigureClientForUrl(OAuthHOST)
                .WithHeader("User-Agent", "Bangumi UWP")
                .BeforeCall(call =>
                {
                    if (IsLogin)
                    {
                        call.Request.Headers.Add("Authorization", $"Bearer {MyToken.Token}");
                    }
                    call.Request.Headers.Add("Cookie", $"chii_searchDateLine={DateTime.Now.ToString()}");
                });
        }

        internal void ConfigureOAuthTransport(
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> oauthTransportOverride,
            Func<bool> useEchForOAuth)
        {
            _oauthTransportOverride = oauthTransportOverride ?? throw new ArgumentNullException(nameof(oauthTransportOverride));
            _useEchForOAuth = useEchForOAuth ?? throw new ArgumentNullException(nameof(useEchForOAuth));
        }

        private bool UseSelectedOAuthTransport => _oauthTransportOverride != null && _useEchForOAuth != null;

        private async Task<T> SendTransportFormAsync<T>(string path, IEnumerable<KeyValuePair<string, string>> fields)
        {
            byte[] body;
            using (var content = new FormUrlEncodedContent(fields))
            {
                body = await content.ReadAsByteArrayAsync().ConfigureAwait(false);
            }

            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["User-Agent"] = "Bangumi UWP",
                ["Cookie"] = $"chii_searchDateLine={DateTime.Now.ToString()}",
                ["Accept"] = "application/json",
                ["Content-Type"] = "application/x-www-form-urlencoded"
            };
            if (IsLogin)
            {
                headers["Authorization"] = $"Bearer {MyToken.Token}";
            }

            ApiTransportResponse response;
            Debug.WriteLine($"[OAuth.Transport] REQUEST method=POST path=/{path} mode={(_useEchForOAuth() ? "ECH" : "System")}");
            try
            {
                response = await _oauthTransportOverride(new Uri($"{OAuthHOST}/{path}"), "POST", headers, body).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                throw new OAuthTransportException(0, "OAuth selected transport failed.", exception);
            }
            if (response == null)
            {
                Debug.WriteLine($"[OAuth.Transport] RESPONSE path=/{path} missing=true");
                throw new OAuthTransportException(0, "OAuth selected transport returned no response.");
            }
            var contentType = response.Headers != null && response.Headers.TryGetValue("Content-Type", out var responseContentType)
                ? responseContentType.Split(';')[0]
                : "unknown";
            Debug.WriteLine($"[OAuth.Transport] RESPONSE path=/{path} status={response.StatusCode} bodyBytes={response.Body?.Length ?? 0} contentType={contentType}");
            if (response.StatusCode < 200 || response.StatusCode > 299)
            {
                Debug.WriteLine($"[OAuth.Transport] REJECTED path=/{path} status={response.StatusCode}");
                throw new OAuthTransportException(response.StatusCode, $"OAuth request failed with HTTP {response.StatusCode}.");
            }

            var json = Encoding.UTF8.GetString(response.Body ?? Array.Empty<byte>());
            try
            {
                var result = JsonSerializer.Deserialize<T>(json);
                Debug.WriteLine($"[OAuth.Transport] PARSE_SUCCESS path=/{path} resolved={!ReferenceEquals(result, null)}");
                return result;
            }
            catch (Exception exception)
            {
                Debug.WriteLine($"[OAuth.Transport] PARSE_FAILED path=/{path} type={exception.GetType().Name}");
                throw;
            }
        }

        private sealed class OAuthTransportException : Exception
        {
            public int StatusCode { get; }

            public OAuthTransportException(int statusCode, string message, Exception innerException = null)
                : base(message, innerException)
            {
                StatusCode = statusCode;
            }
        }

        public async Task GetToken(string code)
        {
            for (int i = 0; i < RetryCount; i++)
            {
                try
                {
                    DebugOutput.WriteLine($"第{i + 1}次尝试获取Token。");
                    if (UseSelectedOAuthTransport)
                    {
                        MyToken = await SendTransportFormAsync<AccessToken>("access_token", new[]
                        {
                            new KeyValuePair<string, string>("grant_type", "authorization_code"),
                            new KeyValuePair<string, string>("client_id", ClientId),
                            new KeyValuePair<string, string>("client_secret", ClientSecret),
                            new KeyValuePair<string, string>("code", code),
                            new KeyValuePair<string, string>("redirect_uri", RedirectUrl)
                        });
                    }
                    else
                    {
                        MyToken = await $"{OAuthHOST}/access_token"
                            .PostUrlEncodedAsync(new
                            {
                                grant_type = "authorization_code",
                                client_id = ClientId,
                                client_secret = ClientSecret,
                                code,
                                redirect_uri = RedirectUrl
                            })
                            .ReceiveJson<AccessToken>();
                    }
                    MyToken.Expires = DateTime.Now.AddSeconds(MyToken.ExpiresIn).ToJsTick();
                    await SaveToken().ConfigureAwait(false);
                    Debug.WriteLine($"[OAuth.Token] EXCHANGE_SUCCESS userIdPresent={MyToken.UserId > 0} expiresInPositive={MyToken.ExpiresIn > 0} scopePresent={!string.IsNullOrWhiteSpace(MyToken.Scope)}");
                    break;
                }
                catch (Exception e)
                {
                    Debug.WriteLine($"[OAuth.Token] EXCHANGE_ATTEMPT_FAILED attempt={i + 1} type={e.GetType().Name}");
                    DebugOutput.WriteLine($"第{i + 1}次尝试获取Token失败。");
                    DebugOutput.WriteLine(e.StackTrace);
                    await Task.Delay(TimeSpan.FromSeconds(2)).ConfigureAwait(false);
                    if (i + 1 >= RetryCount)
                    {
                        throw;
                    }
                }
            }
            if (!IsLogin)
            {
                throw new BgmUnauthorizedException();
            }
        }

        public async Task CheckToken()
        {
            if (!IsLogin)
            {
                throw new BgmUnauthorizedException();
            }

            if (IsTokenChecking)
            {
                return;
            }
            IsTokenChecking = true;
            DebugOutput.WriteLine("检查 Token 有效期。");
            try
            {
                AccessToken tokenStatus;
                if (UseSelectedOAuthTransport)
                {
                    tokenStatus = await SendTransportFormAsync<AccessToken>("token_status", Array.Empty<KeyValuePair<string, string>>());
                }
                else
                {
                    tokenStatus = await $"{OAuthHOST}/token_status"
                        .PostStringAsync(string.Empty)
                        .ReceiveJson<AccessToken>();
                }
                // 若token对应的用户ID不同，
                // 获取1天后的时间戳，离过期不足1天时或过期后，
                // 更新 access_token
                if (tokenStatus.UserId != MyToken.UserId
                    || tokenStatus.Expires < DateTime.Now.AddDays(1).ToJsTick())
                {
                    await RefreshToken().ConfigureAwait(false);
                }
            }
            catch (FlurlHttpException e)
            {
                if (e.Call.HttpResponseMessage.StatusCode == HttpStatusCode.Unauthorized)
                {
                    await RefreshToken().ConfigureAwait(false);
                }
            }
            catch (OAuthTransportException e)
            {
                if (e.StatusCode == (int)HttpStatusCode.Unauthorized)
                {
                    await RefreshToken().ConfigureAwait(false);
                }
            }
            finally
            {
                IsTokenChecking = false;
            }
        }

        public void DeleteUserFiles()
        {
            // 删除用户认证文件
            IsLogin = false;
            FileHelper.DeleteFile(AppFile.Token_data.GetFilePath(_localFolder));
            // 清空缓存
            _bgmCache.Delete();
        }

        private async Task RefreshToken()
        {
            if (!IsLogin)
            {
                throw new BgmUnauthorizedException();
            }

            DebugOutput.WriteLine("刷新Token。");
            for (int i = 0; i < RetryCount; i++)
            {
                try
                {
                    if (UseSelectedOAuthTransport)
                    {
                        MyToken = await SendTransportFormAsync<AccessToken>("access_token", new[]
                        {
                            new KeyValuePair<string, string>("grant_type", "refresh_token"),
                            new KeyValuePair<string, string>("client_id", ClientId),
                            new KeyValuePair<string, string>("client_secret", ClientSecret),
                            new KeyValuePair<string, string>("refresh_token", MyToken.RefreshToken),
                            new KeyValuePair<string, string>("redirect_uri", RedirectUrl)
                        });
                    }
                    else
                    {
                        MyToken = await $"{OAuthHOST}/access_token"
                            .PostUrlEncodedAsync(new
                            {
                                grant_type = "refresh_token",
                                client_id = ClientId,
                                client_secret = ClientSecret,
                                refresh_token = MyToken.RefreshToken,
                                redirect_uri = RedirectUrl
                            })
                            .ReceiveJson<AccessToken>();
                    }
                    MyToken.Expires = DateTime.Now.AddSeconds(MyToken.ExpiresIn).ToJsTick();
                    await SaveToken().ConfigureAwait(false);
                    break;
                }
                catch (FlurlHttpException e)
                {
                    // Refresh token has expired
                    if (e.Call.HttpResponseMessage.StatusCode == HttpStatusCode.BadRequest)
                    {
                        IsLogin = false;
                        throw new BgmUnauthorizedException();
                    }
                }
                catch (OAuthTransportException e)
                {
                    // Refresh token has expired
                    if (e.StatusCode == (int)HttpStatusCode.BadRequest)
                    {
                        IsLogin = false;
                        throw new BgmUnauthorizedException();
                    }
                    DebugOutput.WriteLine($"第{i + 1}次尝试获取Token失败。");
                    DebugOutput.WriteLine(e.StackTrace);
                    await Task.Delay(1000).ConfigureAwait(false);
                    if (i + 1 >= RetryCount)
                    {
                        throw;
                    }
                }
                catch (Exception e)
                {
                    DebugOutput.WriteLine($"第{i + 1}次尝试获取Token失败。");
                    DebugOutput.WriteLine(e.StackTrace);
                    await Task.Delay(1000).ConfigureAwait(false);
                    if (i + 1 >= RetryCount)
                    {
                        throw;
                    }
                }
            }
        }

        /// <summary>
        /// 将 Token 写入文件。
        /// </summary>
        private async Task SaveToken()
        {
            await FileHelper.EncryptAndWriteFileAsync(AppFile.Token_data.GetFilePath(_localFolder),
                                                      JsonSerializer.Serialize(MyToken));
        }

    }
}
