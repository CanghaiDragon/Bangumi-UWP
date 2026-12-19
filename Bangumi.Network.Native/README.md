# Bangumi.Network.Native

An in-process UWP C++/WinRT Runtime Component configured for x86, x64 and ARM64. It reuses the ECH implementation source and public-root bundle from `ConnectionTest`, and selects architecture-specific UWP OpenSSL static libraries by default:

`D:\Bangumi\ConnectionTest\dependencies\openssl-4.0.1-uwp-x86`

`D:\Bangumi\ConnectionTest\dependencies\openssl-4.0.1-uwp-x64`

`D:\Bangumi\ConnectionTest\dependencies\openssl-4.0.1-uwp-arm64`

Set the `OpenSSLRoot` MSBuild property if the shared dependency is stored elsewhere. OpenSSL is not rebuilt by this project. The upstream Apache 2.0 license and build record remain with each dependency. x86, x64 and ARM64 runtime behavior and packaging still require validation on matching devices.

The component exposes `EchHttpClient.SendAsync(url, method, headersJson, body, enableEch, timeout)`. Requests use HTTPS, HTTP/1.1, binary bodies and JSON string-valued headers. Responses return status, response headers and a base64-encoded binary body in a JSON envelope. The component requires ECH; callers needing system TLS must use their system transport. When a caller does not supply `Cookie`, it adds the existing `chii_searchDateLine` cookie for compatibility with the Bangumi service.

Redirects are returned as 3xx responses and are not followed. The request sends `Accept-Encoding: identity`; compressed responses fail explicitly. Response bodies are limited to 64 MiB and headers to 128 KiB. System DNS and ECH DoH target addresses are tried serially. The existing ECH configuration and Bootstrap/DoH caches remain process-local.

The caller's timeout currently applies to target TCP connect and HTTP request/response I/O. Bootstrap and DoH retain the existing fixed 12-second socket timeout and are not yet bounded by the caller's total deadline. Cancellation propagates to the C++/WinRT operation and shuts down an active target socket; it cannot interrupt synchronous DNS, Bootstrap or DoH phases. `Bangumi.Networking.SelectedNetworkTransport` selects the configured backend without automatic fallback. Bangumi API queries and status updates, Toolkit `ImageEx` images, the profile avatar, and OAuth token exchange/status/refresh requests use ECH when the setting is enabled; system mode retains Flurl and the original Toolkit image loader. The interactive authorization page remains on the existing Windows `WebAuthenticationBroker` system network path. ECH write requests use the existing logged-in Bearer token when present; no new login UI or flow is added.
