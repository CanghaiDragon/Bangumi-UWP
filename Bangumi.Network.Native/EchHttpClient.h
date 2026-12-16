#pragma once
#include "EchHttpClient.g.h"

namespace winrt::Bangumi::Network::Native::implementation
{
    struct EchHttpClient : EchHttpClientT<EchHttpClient>
    {
        EchHttpClient() = default;
        Windows::Foundation::IAsyncAction ClearCacheAsync();
        Windows::Foundation::IAsyncOperation<hstring> SendAsync(
            hstring const& url,
            hstring const& method,
            hstring const& headersJson,
            Windows::Storage::Streams::IBuffer const& body,
            bool enableEch,
            Windows::Foundation::TimeSpan const& timeout,
            hstring const& excludedIp);
    };
}

namespace winrt::Bangumi::Network::Native::factory_implementation
{
    struct EchHttpClient : EchHttpClientT<EchHttpClient, implementation::EchHttpClient> {};
}
