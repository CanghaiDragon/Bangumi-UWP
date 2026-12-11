using Bangumi.Api.Common;
using Bangumi.Api.Services;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace Bangumi.Api
{
    /// <summary>
    /// 提供 Api 访问以及缓存管理
    /// </summary>
    public class BangumiApi
    {
        private static IBgmCache _bgmCache;
        private static IBgmOAuth _bgmOAuth;
        private static IBgmApi _bgmApi;
        public static IBgmCache BgmCache { get => _bgmCache ?? throw new NullReferenceException("Not initialized."); }
        public static IBgmOAuth BgmOAuth { get => _bgmOAuth ?? throw new NullReferenceException("Not initialized."); }
        public static IBgmApi BgmApi { get => _bgmApi ?? throw new NullReferenceException("Not initialized."); }

        /// <summary>
        /// 初始化 Api
        /// </summary>
        /// <param name="clientId">App ID</param>
        /// <param name="clientSecret">App Secret</param>
        /// <param name="redirectUrl">回调地址</param>
        /// <param name="localFolder">本地文件夹</param>
        /// <param name="cacheFolder">缓存文件夹</param>
        /// <param name="encryptionDelegate">加密方法</param>
        /// <param name="decryptionDelegate">解密方法</param>
        public static void Init(
            string clientId,
            string clientSecret,
            string redirectUrl,
            string localFolder,
            string cacheFolder,
            Func<string, Task<byte[]>> encryptionDelegate,
            Func<byte[], Task<string>> decryptionDelegate,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> apiTransportOverride = null,
            Func<bool> useEchForApi = null,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> publicPageTransportOverride = null,
            Func<Uri, string, IDictionary<string, string>, byte[], Task<ApiTransportResponse>> authenticatedHtmlTransportOverride = null)
        {
            if (string.IsNullOrEmpty(clientId))
            {
                throw new ArgumentNullException(nameof(clientId));
            }
            if (string.IsNullOrEmpty(clientSecret))
            {
                throw new ArgumentNullException(nameof(clientSecret));
            }
            if (string.IsNullOrEmpty(redirectUrl))
            {
                throw new ArgumentNullException(nameof(redirectUrl));
            }
            if (string.IsNullOrEmpty(localFolder))
            {
                throw new ArgumentNullException(nameof(localFolder));
            }
            FileHelper.EncryptionAsync = encryptionDelegate ?? throw new ArgumentNullException(nameof(encryptionDelegate));
            FileHelper.DecryptionAsync = decryptionDelegate ?? throw new ArgumentNullException(nameof(decryptionDelegate));

            if (_bgmCache == null && _bgmApi == null)
            {
                _bgmCache = new BgmCache(cacheFolder);
                _bgmOAuth = new BgmOAuth(localFolder, _bgmCache, clientId, clientSecret, redirectUrl, apiTransportOverride, useEchForApi);
                _bgmApi = new BgmApi(_bgmCache, _bgmOAuth, apiTransportOverride, useEchForApi, publicPageTransportOverride, authenticatedHtmlTransportOverride);
            }
            else if (apiTransportOverride != null && useEchForApi != null && _bgmApi is BgmApi bgmApi)
            {
                bgmApi.ConfigureApiTransport(apiTransportOverride, useEchForApi);
                if (_bgmOAuth is BgmOAuth bgmOAuth)
                {
                    bgmOAuth.ConfigureOAuthTransport(apiTransportOverride, useEchForApi);
                }
            }

            if (publicPageTransportOverride != null && _bgmApi is BgmApi configuredApi)
            {
                configuredApi.ConfigurePublicPageTransport(publicPageTransportOverride);
            }

            if (authenticatedHtmlTransportOverride != null && _bgmApi is BgmApi authenticatedApi)
            {
                authenticatedApi.ConfigureAuthenticatedHtmlTransport(authenticatedHtmlTransportOverride);
            }
        }
    }
}
