#include "pch.h"
#include "EchHttpClient.h"
#include "EchHttpClient.g.cpp"
#include <cstdint>
#include <climits>
#include <exception>
#include <iomanip>
#include <stdexcept>
#include <openssl/evp.h>
#include <winrt/Windows.Security.Cryptography.h>
#include <winrt/Windows.Storage.Streams.h>
#include <optional>
#include <condition_variable>
#include <future>
#include <iterator>
#include <queue>
#include <shared_mutex>
#include <utility>

using namespace std::chrono;
using namespace winrt;
using namespace Windows::Foundation;

namespace
{
    struct UrlParts { std::string host, path, port = "443"; };
    constexpr uint32_t persistent_cache_format_version = 1;
    constexpr uint32_t target_cache_format_version = 2;
    // ECHConfigList is considered fresh for 7 days and may be used stale for
    // up to 30 days when the bootstrap endpoint is temporarily unreachable.
    constexpr int64_t ech_config_cache_ttl_ms = 7LL * 24 * 60 * 60 * 1000;
    constexpr int64_t ech_config_cache_stale_limit_ms = 30LL * 24 * 60 * 60 * 1000;
    constexpr minutes ech_config_refresh_backoff{ 5 };
    constexpr int64_t target_ip_cache_ttl_ms = 5 * 60 * 1000;
    constexpr int64_t target_ip_stale_grace_ms = 30 * 60 * 1000;
    constexpr auto target_refresh_wait = seconds(45);
    constexpr seconds target_refresh_backoff[] = { seconds(15), seconds(30), seconds(60), seconds(120) };
    constexpr milliseconds connect_stagger{ 250 }, single_connect_timeout{ 12000 };
    constexpr int max_parallel_connects_per_request = 3, max_global_connect_attempts = 16;
    constexpr seconds ip_failure_penalty[] = { seconds(30), seconds(60), seconds(120) };
    constexpr minutes secure_ip_freshness{ 10 }, tcp_ip_freshness{ 5 };
    struct IpHistory
    {
        steady_clock::time_point last_tcp_success{}, last_secure_success{}, penalty_until{};
        long long tcp_ms = -1;
        unsigned tcp_failures = 0;
    };
    std::mutex ip_history_mutex;
    std::unordered_map<std::string, IpHistory> ip_history;
    std::atomic<int> active_connect_attempts{ 0 };
    struct PooledEchConnection
    {
        SOCKET socket = INVALID_SOCKET;
        SSL* ssl = nullptr;
        SSL_CTX* context = nullptr;
        std::string ip;
        steady_clock::time_point idle_since{};
        bool owns_winsock_reference = false;

        ~PooledEchConnection()
        {
            if (ssl) SSL_free(ssl);
            if (socket != INVALID_SOCKET) closesocket(socket);
            if (context) SSL_CTX_free(context);
            if (owns_winsock_reference) WSACleanup();
        }
    };
    constexpr seconds pooled_connection_idle_ttl{ 15 };
    constexpr size_t max_pooled_connections_per_origin = 2, max_pooled_connections_total = 8;
    std::mutex connection_pool_mutex;
    std::unordered_map<std::string, std::vector<std::shared_ptr<PooledEchConnection>>> connection_pool;
    struct TargetIpCacheEntry
    {
        std::vector<std::string> ips;
        int64_t resolved_utc_ms = 0;
        steady_clock::time_point resolved_steady{}, fresh_until_steady{}, stale_until_steady{};
    };
    enum class TargetCacheState { Miss, Fresh, Stale, Expired };
    struct TargetCacheLookup
    {
        TargetCacheState state = TargetCacheState::Miss;
        std::vector<std::string> ips;
        int64_t age_ms = 0;
        bool ech_config_rejected = false;
        std::string ech_config_rejection_reason;
    };
    struct RefreshResult
    {
        bool success = false;
        bool ech_config_rejected = false;
        std::string ech_config_rejection_reason;
        std::vector<std::string> ips;
        std::string error;
        uint64_t refresh_id = 0;
        std::vector<std::string> diagnostics;
    };
    struct RefreshJob { std::string host, config; std::shared_ptr<std::promise<RefreshResult>> promise; uint64_t refresh_id = 0; bool background = false; };
    std::mutex cache_mutex;
    std::shared_mutex request_lifecycle_mutex;
    std::string cached_ech_config;
    steady_clock::time_point ech_config_created{};
    steady_clock::time_point ech_refresh_retry_after{};
    uint64_t ech_config_generation = 0;
    std::atomic<uint64_t> ech_rejection_refresh_generation{ 0 };
    std::mutex ech_rejection_refresh_mutex;
    std::mutex ech_fetch_mutex;
    std::shared_future<std::string> ech_fetch_future;
    std::shared_ptr<std::promise<std::string>> ech_fetch_promise;
    std::unordered_map<std::string, TargetIpCacheEntry> ip_cache;
    std::mutex ech_disk_load_mutex, ech_disk_write_mutex, ip_disk_load_mutex, ip_disk_write_mutex;
    bool ech_disk_loaded = false, ip_disk_loaded = false;
    std::mutex refresh_mutex;
    std::condition_variable refresh_cv;
    std::queue<RefreshJob> refresh_queue;
    std::unordered_map<std::string, std::shared_future<RefreshResult>> active_refreshes;
    std::unordered_map<std::string, uint64_t> active_refresh_ids;
    std::atomic<uint64_t> next_refresh_id{ 1 };
    std::unordered_map<std::string, unsigned> refresh_failures;
    std::unordered_map<std::string, steady_clock::time_point> refresh_backoff_until;
    bool refresh_worker_started = false, refresh_worker_stopping = false;
    std::thread refresh_worker;
    std::vector<std::string> const builtin_cloudflare_ips{ "104.16.248.249", "104.16.249.249", "1.1.1.1", "1.0.0.1" };
    constexpr size_t max_http_body_bytes = 64 * 1024 * 1024;
    struct ChunkedResponseState
    {
        size_t offset = 0;
        size_t trailer_bytes = 0;
        uint64_t pending_chunk_size = 0;
        uint64_t decoded_size = 0;
        std::string decoded;
        bool reading_chunk_data = false;
        bool reading_trailers = false;
        bool complete = false;

        bool Update(std::string const& wire)
        {
            while (!complete)
            {
                if (reading_chunk_data)
                {
                    if (pending_chunk_size > wire.size() - offset || wire.size() - offset - static_cast<size_t>(pending_chunk_size) < 2) return false;
                    const auto chunk_end = offset + static_cast<size_t>(pending_chunk_size);
                    if (wire.compare(chunk_end, 2, "\r\n") != 0) throw hresult_error(E_FAIL, L"HTTP chunk data terminator is invalid");
                    decoded.append(wire, offset, static_cast<size_t>(pending_chunk_size));
                    offset = chunk_end + 2;
                    pending_chunk_size = 0;
                    reading_chunk_data = false;
                    continue;
                }

                const auto line_end = wire.find("\r\n", offset);
                if (line_end == std::string::npos) return false;
                const auto line_size = line_end - offset;
                if (reading_trailers)
                {
                    trailer_bytes += line_size + 2;
                    if (trailer_bytes > 128 * 1024) throw hresult_error(E_FAIL, L"HTTP chunk trailers exceed size limit");
                }
                const auto line = wire.substr(offset, line_size);
                offset = line_end + 2;

                if (reading_trailers)
                {
                    if (line.empty())
                    {
                        complete = true;
                        return true;
                    }
                    const auto colon = line.find(':');
                    if (colon == std::string::npos || colon == 0) throw hresult_error(E_FAIL, L"HTTP chunk trailer is invalid");
                    continue;
                }

                auto size_text = line;
                const auto extension = size_text.find(';');
                if (extension != std::string::npos) size_text.resize(extension);
                if (size_text.empty() || !std::all_of(size_text.begin(), size_text.end(), [](unsigned char c) { return std::isxdigit(c) != 0; }))
                    throw hresult_error(E_FAIL, L"HTTP chunk size is invalid");

                uint64_t chunk_size = 0;
                try
                {
                    size_t consumed = 0;
                    chunk_size = std::stoull(size_text, &consumed, 16);
                    if (consumed != size_text.size()) throw std::invalid_argument("chunk size");
                }
                catch (...)
                {
                    throw hresult_error(E_FAIL, L"HTTP chunk size is invalid");
                }

                if (chunk_size == 0)
                {
                    reading_trailers = true;
                    continue;
                }
                if (chunk_size > max_http_body_bytes || decoded_size > max_http_body_bytes - chunk_size)
                    throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit");
                decoded_size += chunk_size;
                pending_chunk_size = chunk_size;
                reading_chunk_data = true;
            }
            return true;
        }
    };
    std::string decode_chunked(std::string const& wire)
    {
        ChunkedResponseState state;
        if (!state.Update(wire)) throw hresult_error(E_FAIL, L"HTTP chunked response is incomplete");
        if (state.offset != wire.size()) throw hresult_error(E_FAIL, L"Unexpected data after terminal HTTP chunk");
        return state.decoded;
    }

    std::string utf8(hstring const& value) { return to_string(value); }
    std::string json_escape(std::string const& s)
    {
        std::ostringstream o;
        for (unsigned char c : s) { if (c == '"' || c == '\\') o << '\\' << c; else if (c == '\n') o << "\\n"; else if (c == '\r') o << "\\r"; else if (c >= 0x20) o << c; }
        return o.str();
    }
    std::string lower_ascii(std::string s)
    {
        std::transform(s.begin(), s.end(), s.begin(), [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        return s;
    }
#if defined(BANGUMI_DEBUG_OUTPUT)
    void stage(Windows::Data::Json::JsonArray const& logs, std::string const& text);
#else
    #define stage(logs, text) ((void)0)
#endif
    std::string escape_diagnostic(std::string const& value)
    {
        std::ostringstream out;
        for (unsigned char c : value)
        {
            if (c == '\\') out << "\\\\";
            else if (c == '\r') out << "\\r";
            else if (c == '\n') out << "\\n";
            else if (c == '\t') out << "\\t";
            else if (c < 0x20 || c == 0x7f) out << "\\x" << std::hex << std::setw(2) << std::setfill('0') << static_cast<unsigned int>(c) << std::dec;
            else out << static_cast<char>(c);
        }
        return out.str();
    }
    void log_url_bytes(Windows::Data::Json::JsonArray const& logs, std::string const& label, std::string const& value)
    {
#if defined(BANGUMI_DEBUG_OUTPUT)
        std::ostringstream hex;
        auto count = (std::min)(value.size(), static_cast<size_t>(96));
        for (size_t i = 0; i < count; ++i)
        {
            if (i) hex << ' ';
            hex << std::uppercase << std::hex << std::setw(2) << std::setfill('0') << static_cast<unsigned int>(static_cast<unsigned char>(value[i]));
        }
        stage(logs, label + " url='" + escape_diagnostic(value) + "'; utf8_bytes=" + std::to_string(value.size()) + "; utf8_hex_prefix=" + hex.str());
#else
        (void)logs;
        (void)label;
        (void)value;
#endif
    }
    bool is_ip_literal(std::string const& value)
    {
        IN_ADDR ipv4{};
        IN6_ADDR ipv6{};
        return InetPtonA(AF_INET, value.c_str(), &ipv4) == 1 || InetPtonA(AF_INET6, value.c_str(), &ipv6) == 1;
    }
    uint32_t ipv4_value(unsigned a, unsigned b, unsigned c, unsigned d)
    {
        return (static_cast<uint32_t>(a) << 24) | (static_cast<uint32_t>(b) << 16) | (static_cast<uint32_t>(c) << 8) | static_cast<uint32_t>(d);
    }
    std::string format_ip_list(std::vector<std::string> const& ips)
    {
        std::string out = "[";
        for (size_t i = 0; i < ips.size(); ++i) { if (i) out += ", "; out += ips[i]; }
        return out + "]";
    }
    bool is_cloudflare_ipv4(std::string const& value)
    {
        IN_ADDR address{};
        if (InetPtonA(AF_INET, value.c_str(), &address) != 1) return false;
        const uint32_t ip = ntohl(address.S_un.S_addr);
        static const std::pair<uint32_t, unsigned> ranges[] = {
            { ipv4_value(104, 16, 0, 0), 13 }, { ipv4_value(104, 24, 0, 0), 14 },
            { ipv4_value(172, 64, 0, 0), 13 }, { ipv4_value(131, 0, 72, 0), 22 },
            { ipv4_value(162, 158, 0, 0), 15 }, { ipv4_value(190, 93, 240, 0), 20 },
            { ipv4_value(188, 114, 96, 0), 20 }, { ipv4_value(197, 234, 240, 0), 22 },
            { ipv4_value(198, 41, 128, 0), 17 }, { ipv4_value(173, 245, 48, 0), 20 },
            { ipv4_value(103, 21, 244, 0), 22 }, { ipv4_value(103, 22, 200, 0), 22 },
            { ipv4_value(103, 31, 4, 0), 22 }, { ipv4_value(141, 101, 64, 0), 18 },
            { ipv4_value(108, 162, 192, 0), 18 }
        };
        for (auto const& range : ranges)
        {
            const uint32_t mask = 0xFFFFFFFFu << (32 - range.second);
            if ((ip & mask) == (range.first & mask)) return true;
        }
        return false;
    }
    int64_t utc_now_ms()
    {
        return duration_cast<milliseconds>(system_clock::now().time_since_epoch()).count();
    }
    bool valid_cache_domain(std::string const& host)
    {
        return !host.empty() && host.size() <= 253 && host.find('/') == std::string::npos && host.find(':') == std::string::npos &&
            std::all_of(host.begin(), host.end(), [](unsigned char c) { return std::isalnum(c) || c == '.' || c == '-'; });
    }
    std::string cache_base64_encode(std::string const& bytes)
    {
        if (bytes.empty() || bytes.size() > static_cast<size_t>(INT_MAX)) return {};
        std::string result(4 * ((bytes.size() + 2) / 3) + 1, '\0');
        const int length = EVP_EncodeBlock(reinterpret_cast<unsigned char*>(&result[0]), reinterpret_cast<unsigned char const*>(bytes.data()), static_cast<int>(bytes.size()));
        if (length <= 0) return {};
        result.resize(static_cast<size_t>(length));
        return result;
    }
    std::string cache_base64_decode(std::string const& encoded)
    {
        if (encoded.empty() || encoded.size() > 90000 || encoded.size() % 4 != 0) return {};
        std::string result((encoded.size() / 4) * 3, '\0');
        const int decoded = EVP_DecodeBlock(reinterpret_cast<unsigned char*>(&result[0]), reinterpret_cast<unsigned char const*>(encoded.data()), static_cast<int>(encoded.size()));
        if (decoded < 0) return {};
        const size_t padding = encoded.size() >= 2 && encoded.substr(encoded.size() - 2) == "==" ? 2 : encoded.back() == '=' ? 1 : 0;
        if (static_cast<size_t>(decoded) < padding) return {};
        result.resize(static_cast<size_t>(decoded) - padding);
        return result;
    }
    bool validate_cached_ech_config(SSL_CTX* ctx, std::string const& config)
    {
        if (!ctx || config.empty() || config.size() > OSSL_ECH_MAX_ECHCONFIG_LEN) return false;
        SSL* probe = SSL_new(ctx);
        if (!probe) return false;
        const int valid = SSL_set1_ech_config_list(probe, reinterpret_cast<unsigned char const*>(config.data()), config.size());
        SSL_free(probe);
        if (valid != 1) ERR_clear_error();
        return valid == 1;
    }
    void invalidate_ech_cache(Windows::Data::Json::JsonArray const& logs)
    {
        std::lock_guard<std::mutex> write_lock(ech_disk_write_mutex);
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            cached_ech_config.clear();
            ech_config_created = {};
            ech_refresh_retry_after = {};
            ech_disk_loaded = true;
        }
        try
        {
            auto folder = Windows::Storage::ApplicationData::Current().LocalFolder();
            auto file = folder.GetFileAsync(L"Bangumi-ech-config-cache-v1.json").get();
            file.DeleteAsync().get();
        }
        catch (...) {}
        stage(logs, "ECH_CONFIG_CACHE=invalidated_after_ech_rejection");
    }
    bool atomic_write_cache_file(std::wstring const& filename, std::string const& contents, Windows::Data::Json::JsonArray const& logs, char const* kind)
    {
        try
        {
            auto folder = Windows::Storage::ApplicationData::Current().LocalFolder();
            auto target = folder.CreateFileAsync(filename, Windows::Storage::CreationCollisionOption::OpenIfExists).get();
            auto temporary = folder.CreateFileAsync(filename + L".tmp", Windows::Storage::CreationCollisionOption::ReplaceExisting).get();
            Windows::Storage::FileIO::WriteTextAsync(temporary, to_hstring(contents)).get();
            temporary.MoveAndReplaceAsync(target).get();
            stage(logs, std::string("CACHE_PERSIST_SAVE kind=") + kind + " result=success");
            return true;
        }
        catch (hresult_error const& e)
        {
            stage(logs, std::string("CACHE_PERSIST_SAVE kind=") + kind + " result=failed HRESULT=" + std::to_string(static_cast<uint32_t>(e.code())));
            return false;
        }
    }
    bool ensure_ech_cache_loaded(SSL_CTX* ctx, Windows::Data::Json::JsonArray const& logs)
    {
        std::lock_guard<std::mutex> load_lock(ech_disk_load_mutex);
        { std::lock_guard<std::mutex> lock(cache_mutex); if (ech_disk_loaded) return !cached_ech_config.empty() && steady_clock::now() - ech_config_created < milliseconds(ech_config_cache_stale_limit_ms); }
        bool loaded = false;
        try
        {
            auto folder = Windows::Storage::ApplicationData::Current().LocalFolder();
            auto file = folder.GetFileAsync(L"Bangumi-ech-config-cache-v1.json").get();
            auto root = Windows::Data::Json::JsonObject::Parse(Windows::Storage::FileIO::ReadTextAsync(file).get());
            if (root.GetNamedNumber(L"formatVersion", -1) != persistent_cache_format_version ||
                utf8(root.GetNamedString(L"source", L"")) != "cloudflare-ech.com" ||
                utf8(root.GetNamedString(L"scope", L"")) != "Cloudflare ECHConfigList") throw std::runtime_error("ECH cache metadata mismatch");
            auto config = cache_base64_decode(utf8(root.GetNamedString(L"configListBase64", L"")));
            const auto fetched = static_cast<int64_t>(root.GetNamedNumber(L"fetchedUtcMs", 0));
            const auto now = utc_now_ms();
            if (fetched <= 0 || now < fetched || now - fetched >= ech_config_cache_stale_limit_ms || !validate_cached_ech_config(ctx, config))
                throw std::runtime_error("ECH cache expired or invalid");
            { std::lock_guard<std::mutex> lock(cache_mutex); if (cached_ech_config.empty()) { cached_ech_config = config; ech_config_created = steady_clock::now() - milliseconds(now - fetched); } ech_disk_loaded = true; }
            loaded = true;
        }
        catch (hresult_error const&) { std::lock_guard<std::mutex> lock(cache_mutex); ech_disk_loaded = true; }
        catch (std::exception const&) { std::lock_guard<std::mutex> lock(cache_mutex); ech_disk_loaded = true; }
        stage(logs, std::string("CACHE_PERSIST_LOAD kind=ech_config result=") + (loaded ? "validated" : "miss_or_invalid"));
        return loaded;
    }
    void persist_ech_cache(std::string const& config, int64_t fetched_utc_ms, Windows::Data::Json::JsonArray const& logs)
    {
        std::lock_guard<std::mutex> write_lock(ech_disk_write_mutex);
        auto encoded = cache_base64_encode(config);
        if (encoded.empty()) return;
        auto root = Windows::Data::Json::JsonObject{};
        root.Insert(L"formatVersion", Windows::Data::Json::JsonValue::CreateNumberValue(persistent_cache_format_version));
        root.Insert(L"configListBase64", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(encoded)));
        root.Insert(L"fetchedUtcMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(fetched_utc_ms)));
        root.Insert(L"source", Windows::Data::Json::JsonValue::CreateStringValue(L"cloudflare-ech.com"));
        root.Insert(L"scope", Windows::Data::Json::JsonValue::CreateStringValue(L"Cloudflare ECHConfigList"));
        atomic_write_cache_file(L"Bangumi-ech-config-cache-v1.json", to_string(root.Stringify()), logs, "ech_config");
    }
    bool ensure_ip_cache_loaded(Windows::Data::Json::JsonArray const& logs)
    {
        std::lock_guard<std::mutex> load_lock(ip_disk_load_mutex);
        { std::lock_guard<std::mutex> lock(cache_mutex); if (ip_disk_loaded) return true; }
        bool loaded = false;
        try
        {
            auto folder = Windows::Storage::ApplicationData::Current().LocalFolder();
            auto file = folder.GetFileAsync(L"Bangumi-target-ip-cache-v1.json").get();
            auto root = Windows::Data::Json::JsonObject::Parse(Windows::Storage::FileIO::ReadTextAsync(file).get());
            const auto format_version = static_cast<uint32_t>(root.GetNamedNumber(L"formatVersion", -1));
            if (format_version != 1 && format_version != target_cache_format_version) throw std::runtime_error("IP cache format mismatch");
            const auto now = utc_now_ms();
            auto entries = root.GetNamedObject(L"entries");
            std::unordered_map<std::string, TargetIpCacheEntry> candidates;
            for (auto const& pair : entries)
            {
                auto host = lower_ascii(utf8(pair.Key()));
                if (!valid_cache_domain(host)) continue;
                auto item = pair.Value().GetObject();
                const auto resolved = static_cast<int64_t>(item.GetNamedNumber(L"resolvedUtcMs", 0));
                const auto fresh_until = format_version >= 2 ? static_cast<int64_t>(item.GetNamedNumber(L"freshUntilUtcMs", 0)) : resolved + target_ip_cache_ttl_ms;
                const auto stale_until = format_version >= 2 ? static_cast<int64_t>(item.GetNamedNumber(L"staleUntilUtcMs", 0)) : resolved + target_ip_cache_ttl_ms + target_ip_stale_grace_ms;
                if (resolved <= 0 || now < resolved || now - resolved > 24 * 60 * 60 * 1000LL ||
                    fresh_until < resolved || fresh_until > resolved + target_ip_cache_ttl_ms ||
                    stale_until < fresh_until || stale_until > fresh_until + target_ip_stale_grace_ms || now >= stale_until) continue;
                std::vector<std::string> ips;
                for (auto const& value : item.GetNamedArray(L"ips"))
                {
                    auto address = utf8(value.GetString());
                    if (is_cloudflare_ipv4(address) && std::find(ips.begin(), ips.end(), address) == ips.end()) ips.push_back(address);
                }
                if (!ips.empty())
                {
                    const auto steady_now = steady_clock::now();
                    candidates[host] = TargetIpCacheEntry{ ips, resolved, steady_now - milliseconds(now - resolved),
                        steady_now + milliseconds(fresh_until - now), steady_now + milliseconds(stale_until - now) };
                }
            }
            { std::lock_guard<std::mutex> lock(cache_mutex); for (auto& item : candidates) if (ip_cache.find(item.first) == ip_cache.end()) ip_cache.emplace(item.first, std::move(item.second)); ip_disk_loaded = true; }
            loaded = true;
        }
        catch (hresult_error const&) { std::lock_guard<std::mutex> lock(cache_mutex); ip_disk_loaded = true; }
        catch (std::exception const&) { std::lock_guard<std::mutex> lock(cache_mutex); ip_disk_loaded = true; }
        stage(logs, std::string("CACHE_PERSIST_LOAD kind=target_ip result=") + (loaded ? "validated" : "miss_or_invalid"));
        return loaded;
    }
    void persist_ip_cache(Windows::Data::Json::JsonArray const& logs)
    {
        std::lock_guard<std::mutex> write_lock(ip_disk_write_mutex);
        const auto now_steady = steady_clock::now();
        const auto now_utc = utc_now_ms();
        auto root = Windows::Data::Json::JsonObject{};
        root.Insert(L"formatVersion", Windows::Data::Json::JsonValue::CreateNumberValue(target_cache_format_version));
        auto entries = Windows::Data::Json::JsonObject{};
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            for (auto const& item : ip_cache)
            {
                if (!valid_cache_domain(item.first) || item.second.ips.empty() || item.second.resolved_steady == steady_clock::time_point{} || now_steady < item.second.resolved_steady || now_steady >= item.second.stale_until_steady) continue;
                const auto age = duration_cast<milliseconds>(now_steady - item.second.resolved_steady).count();
                auto record = Windows::Data::Json::JsonObject{};
                auto ips = Windows::Data::Json::JsonArray{};
                for (auto const& address : item.second.ips) if (is_cloudflare_ipv4(address)) ips.Append(Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(address)));
                if (ips.Size() == 0) continue;
                record.Insert(L"ips", ips);
                record.Insert(L"resolvedUtcMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(item.second.resolved_utc_ms > 0 ? item.second.resolved_utc_ms : now_utc - age)));
                record.Insert(L"freshUntilUtcMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(item.second.resolved_utc_ms + target_ip_cache_ttl_ms)));
                record.Insert(L"staleUntilUtcMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(item.second.resolved_utc_ms + target_ip_cache_ttl_ms + target_ip_stale_grace_ms)));
                entries.Insert(to_hstring(item.first), record);
            }
        }
        root.Insert(L"entries", entries);
        atomic_write_cache_file(L"Bangumi-target-ip-cache-v1.json", to_string(root.Stringify()), logs, "target_ip");
    }
    TargetCacheLookup lookup_target_cache(std::string const& host, Windows::Data::Json::JsonArray const& logs)
    {
        ensure_ip_cache_loaded(logs);
        TargetCacheLookup result;
        const auto now = steady_clock::now();
        const auto key = lower_ascii(host);
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            auto item = ip_cache.find(key);
            if (item == ip_cache.end()) result.state = TargetCacheState::Miss;
            else
            {
                auto const& entry = item->second;
                if (entry.resolved_steady == steady_clock::time_point{} || now < entry.resolved_steady || now >= entry.stale_until_steady) result.state = TargetCacheState::Expired;
                else if (now <= entry.fresh_until_steady) result.state = TargetCacheState::Fresh;
                else result.state = TargetCacheState::Stale;
                result.ips = entry.ips;
                result.age_ms = (std::max)(int64_t(0), duration_cast<milliseconds>(now - entry.resolved_steady).count());
            }
        }
        const char* state = result.state == TargetCacheState::Fresh ? "FRESH" : result.state == TargetCacheState::Stale ? "STALE" : result.state == TargetCacheState::Expired ? "EXPIRED" : "MISS";
        stage(logs, std::string("TARGET_IP_CACHE_STATE=") + state + "; age_ms=" + std::to_string(result.age_ms));
        if (result.state == TargetCacheState::Fresh) stage(logs, "TARGET_IP_CACHE=hit");
        else if (result.state == TargetCacheState::Stale) stage(logs, "TARGET_IP_CACHE=stale; background refresh scheduled");
        else stage(logs, "TARGET_IP_CACHE=miss");
        return result;
    }
    bool update_target_cache(std::string const& host, std::vector<std::string> const& addresses, Windows::Data::Json::JsonArray const& logs)
    {
        auto key = lower_ascii(host);
        if (!valid_cache_domain(key)) return false;
        std::vector<std::string> ips;
        for (auto const& address : addresses)
            if (is_cloudflare_ipv4(address) && std::find(ips.begin(), ips.end(), address) == ips.end()) ips.push_back(address);
        if (ips.empty()) return false;
        const auto utc = utc_now_ms();
        const auto steady = steady_clock::now();
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            ip_cache[key] = TargetIpCacheEntry{ ips, utc, steady, steady + milliseconds(target_ip_cache_ttl_ms), steady + milliseconds(target_ip_cache_ttl_ms + target_ip_stale_grace_ms) };
            ip_disk_loaded = true;
        }
        persist_ip_cache(logs);
        return true;
    }
    std::vector<std::string> discover_cloudflare_ips(Windows::Data::Json::JsonArray const& logs)
    {
        std::vector<std::string> resolved;
        addrinfo hints{}; hints.ai_family = AF_INET; hints.ai_socktype = SOCK_STREAM; hints.ai_protocol = IPPROTO_TCP;
        addrinfo* results = nullptr;
        const int rc = getaddrinfo("cloudflare-dns.com", "443", &hints, &results);
        if (rc == 0 && results)
        {
            for (auto p = results; p; p = p->ai_next)
            {
                auto address = reinterpret_cast<sockaddr_in*>(p->ai_addr);
                char text[INET_ADDRSTRLEN]{};
                if (InetNtopA(AF_INET, &address->sin_addr, text, sizeof(text))) resolved.emplace_back(text);
            }
            freeaddrinfo(results);
        }
        else stage(logs, "BOOTSTRAP_DNS_FAILED host=cloudflare-dns.com rc=" + std::to_string(rc));

        std::vector<std::string> filtered;
        for (auto const& address : resolved)
            if (is_cloudflare_ipv4(address) && std::find(filtered.begin(), filtered.end(), address) == filtered.end()) filtered.push_back(address);
        stage(logs, "BOOTSTRAP_IP_SOURCE=system DNS for cloudflare-dns.com; resolved=" + format_ip_list(resolved));
        if (!resolved.empty() && filtered.size() != resolved.size()) stage(logs, "BOOTSTRAP_IP_FILTERED non-Cloudflare IPv4 addresses");
        if (filtered.empty())
        {
            stage(logs, "BOOTSTRAP_IP_SOURCE=Android-compatible built-in fallback; candidates=[104.16.248.249, 104.16.249.249, 1.1.1.1, 1.0.0.1]");
            return builtin_cloudflare_ips;
        }
        stage(logs, "BOOTSTRAP_IP_SOURCE=system DNS filtered to Cloudflare CIDRs; candidates=" + format_ip_list(filtered));
        return filtered;
    }
    std::string normalize_url(std::string url)
    {
        const std::string bom("\xEF\xBB\xBF", 3);
        if (url.compare(0, bom.size(), bom) == 0) url.erase(0, bom.size());
        auto is_space = [](unsigned char c) { return c == ' ' || c == '\t' || c == '\r' || c == '\n'; };
        while (!url.empty() && is_space(static_cast<unsigned char>(url.front()))) url.erase(url.begin());
        while (!url.empty() && is_space(static_cast<unsigned char>(url.back()))) url.pop_back();
        return url;
    }
    UrlParts parse_url(std::string const& url)
    {
        if (url.size() < 8 || lower_ascii(url.substr(0, 8)) != "https://") throw hresult_invalid_argument(L"URL 必须以 https:// 开头（原始输入见 URL_PRE_PARSE 日志）");
        auto start = 8u; auto slash = url.find_first_of("/?#", start);
        auto host = url.substr(start, slash == std::string::npos ? std::string::npos : slash - start);
        if (host.empty() || host.find('@') != std::string::npos) throw hresult_invalid_argument(L"URL host 格式不支持");
        std::string port = "443";
        auto port_separator = host.rfind(':');
        if (port_separator != std::string::npos)
        {
            if (host.find(':') != port_separator) throw hresult_invalid_argument(L"IPv6 URL 暂不支持");
            port = host.substr(port_separator + 1);
            host.resize(port_separator);
            if (port.empty() || !std::all_of(port.begin(), port.end(), [](unsigned char c) { return std::isdigit(c); })) throw hresult_invalid_argument(L"URL 端口无效");
        }
        auto path = slash == std::string::npos ? "/" : url[slash] == '/' ? url.substr(slash) : "/" + url.substr(slash);
        auto fragment = path.find('#'); if (fragment != std::string::npos) path.resize(fragment);
        return { host, path, port };
    }
#if defined(BANGUMI_DEBUG_OUTPUT)
    void stage(Windows::Data::Json::JsonArray const& logs, std::string const& text) { logs.Append(Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(text))); }
#endif
    std::string connection_pool_key(std::string const& host, std::string const& port) { return lower_ascii(host) + "|" + port; }
    std::shared_ptr<PooledEchConnection> take_pooled_connection(std::string const& key, Windows::Data::Json::JsonArray const& logs)
    {
        while (true)
        {
            std::shared_ptr<PooledEchConnection> candidate;
            {
                std::lock_guard<std::mutex> lock(connection_pool_mutex);
                auto found = connection_pool.find(key);
                if (found == connection_pool.end() || found->second.empty()) break;
                candidate = std::move(found->second.back());
                found->second.pop_back();
                if (found->second.empty()) connection_pool.erase(found);
            }
            if (!candidate) continue;
            if (steady_clock::now() - candidate->idle_since > pooled_connection_idle_ttl)
            {
                stage(logs, "ECH_CONNECTION_POOL=EXPIRED ip=" + candidate->ip);
                candidate.reset();
                continue;
            }
            fd_set readable; FD_ZERO(&readable); FD_SET(candidate->socket, &readable);
            timeval poll{};
            const int selected = select(0, &readable, nullptr, nullptr, &poll);
            if (selected != 0)
            {
                stage(logs, "ECH_CONNECTION_POOL=STALE ip=" + candidate->ip);
                candidate.reset();
                continue;
            }
            stage(logs, "ECH_CONNECTION_POOL=HIT ip=" + candidate->ip);
            return candidate;
        }
        stage(logs, "ECH_CONNECTION_POOL=MISS");
        return nullptr;
    }
    bool store_pooled_connection(std::string const& key, std::shared_ptr<PooledEchConnection> connection, Windows::Data::Json::JsonArray const& logs)
    {
        std::shared_ptr<PooledEchConnection> evicted;
        bool stored = false;
        {
            std::lock_guard<std::mutex> lock(connection_pool_mutex);
            size_t total = 0;
            for (auto const& entry : connection_pool) total += entry.second.size();
            if (total >= max_pooled_connections_total)
            {
                auto oldest_origin = connection_pool.end();
                size_t oldest_index = 0;
                auto oldest_time = steady_clock::time_point::max();
                for (auto it = connection_pool.begin(); it != connection_pool.end(); ++it)
                    for (size_t i = 0; i < it->second.size(); ++i)
                        if (it->second[i]->idle_since < oldest_time) { oldest_time = it->second[i]->idle_since; oldest_origin = it; oldest_index = i; }
                if (oldest_origin != connection_pool.end())
                {
                    evicted = std::move(oldest_origin->second[oldest_index]);
                    oldest_origin->second.erase(oldest_origin->second.begin() + oldest_index);
                    if (oldest_origin->second.empty()) connection_pool.erase(oldest_origin);
                }
            }
            auto& entries = connection_pool[key];
            if (entries.size() < max_pooled_connections_per_origin)
            {
                connection->idle_since = steady_clock::now();
                entries.push_back(std::move(connection));
                stored = true;
            }
            else if (entries.empty()) connection_pool.erase(key);
        }
        if (evicted) stage(logs, "ECH_CONNECTION_POOL=EVICTED ip=" + evicted->ip);
        if (stored) stage(logs, "ECH_CONNECTION_POOL=STORED");
        return stored;
    }

    std::string socket_error_name(int code)
    {
        switch (code)
        {
        case WSAETIMEDOUT: return "WSAETIMEDOUT";
        case WSAECONNREFUSED: return "WSAECONNREFUSED";
        case WSAENETUNREACH: return "WSAENETUNREACH";
        case WSAEHOSTUNREACH: return "WSAEHOSTUNREACH";
        case WSAEADDRNOTAVAIL: return "WSAEADDRNOTAVAIL";
        case WSAEWOULDBLOCK: return "WSAEWOULDBLOCK";
        case WSAEINPROGRESS: return "WSAEINPROGRESS";
        case WSA_OPERATION_ABORTED: return "WSA_OPERATION_ABORTED";
        default: return "WSA_UNKNOWN";
        }
    }
    char const* ssl_error_name(int code)
    {
        switch (code)
        {
        case SSL_ERROR_NONE: return "SSL_ERROR_NONE";
        case SSL_ERROR_SSL: return "SSL_ERROR_SSL";
        case SSL_ERROR_WANT_READ: return "SSL_ERROR_WANT_READ";
        case SSL_ERROR_WANT_WRITE: return "SSL_ERROR_WANT_WRITE";
        case SSL_ERROR_SYSCALL: return "SSL_ERROR_SYSCALL";
        case SSL_ERROR_ZERO_RETURN: return "SSL_ERROR_ZERO_RETURN";
        default: return "SSL_ERROR_OTHER";
        }
    }
    char const* ech_status_name(int status)
    {
        switch (status)
        {
        case SSL_ECH_STATUS_BACKEND: return "SSL_ECH_STATUS_BACKEND";
        case SSL_ECH_STATUS_GREASE_ECH: return "SSL_ECH_STATUS_GREASE_ECH";
        case SSL_ECH_STATUS_GREASE: return "SSL_ECH_STATUS_GREASE";
        case SSL_ECH_STATUS_SUCCESS: return "SSL_ECH_STATUS_SUCCESS";
        case SSL_ECH_STATUS_FAILED: return "SSL_ECH_STATUS_FAILED";
        case SSL_ECH_STATUS_BAD_CALL: return "SSL_ECH_STATUS_BAD_CALL";
        case SSL_ECH_STATUS_NOT_TRIED: return "SSL_ECH_STATUS_NOT_TRIED";
        case SSL_ECH_STATUS_BAD_NAME: return "SSL_ECH_STATUS_BAD_NAME";
        case SSL_ECH_STATUS_NOT_CONFIGURED: return "SSL_ECH_STATUS_NOT_CONFIGURED";
        case SSL_ECH_STATUS_FAILED_ECH: return "SSL_ECH_STATUS_FAILED_ECH";
        case SSL_ECH_STATUS_FAILED_ECH_BAD_NAME: return "SSL_ECH_STATUS_FAILED_ECH_BAD_NAME";
        default: return "SSL_ECH_STATUS_UNKNOWN";
        }
    }
    int log_ech_status(SSL* ssl, Windows::Data::Json::JsonArray const& logs, std::string const& prefix)
    {
        char* inner_sni = nullptr;
        char* outer_sni = nullptr;
        const int status = SSL_ech_get1_status(ssl, &inner_sni, &outer_sni);
        stage(logs, std::string(prefix) + " status=" + std::to_string(status) + " (" + ech_status_name(status) + "); inner_sni=" + (inner_sni ? inner_sni : "<none>") + "; outer_sni=" + (outer_sni ? outer_sni : "<automatic; implicit ECHConfig public_name is not exposed by this status result>"));
        OPENSSL_free(inner_sni);
        OPENSSL_free(outer_sni);
        return status;
    }
    bool is_ech_config_rejection(std::string const& failure_reason)
    {
        // Only a confirmed ECH rejection invalidates cached configuration.
        // Other ECH and TLS handshake errors must remain ordinary failures.
        return failure_reason == "ECH_CONFIG_REJECTED";
    }
    int log_tls_failure(SSL* ssl, int ret, Windows::Data::Json::JsonArray const& logs, char const* operation, bool* ech_required_error = nullptr)
    {
        // SSL_get_error must immediately follow the failed TLS operation.
        const int ssl_error = SSL_get_error(ssl, ret);
        const int winsock_error = WSAGetLastError();
        stage(logs, std::string(operation) + " ret=" + std::to_string(ret) + "; SSL_get_error=" + std::to_string(ssl_error) + " (" + ssl_error_name(ssl_error) + ")" + (ssl_error == SSL_ERROR_SYSCALL ? "; WSAGetLastError=" + std::to_string(winsock_error) + " (" + socket_error_name(winsock_error) + ")" : "; WSAGetLastError=not_applicable"));
        bool any = false;
        for (unsigned long err = ERR_get_error(); err != 0; err = ERR_get_error())
        {
            char message[256]{};
            ERR_error_string_n(err, message, sizeof(message));
            stage(logs, std::string(operation) + " OPENSSL_ERROR=" + message);
            if (ech_required_error && lower_ascii(message).find("ech required") != std::string::npos) *ech_required_error = true;
            any = true;
        }
        if (!any) stage(logs, std::string(operation) + " OPENSSL_ERROR_QUEUE=empty");
        return ssl_error;
    }
    SOCKET connect_ip(std::string const& ip, std::string const& port, Windows::Data::Json::JsonArray const& logs, uint32_t timeout_ms, HANDLE cancel_event = nullptr, std::atomic<bool>* stop = nullptr, uint32_t socket_io_timeout_ms = 0)
    {
        addrinfo hints{}; hints.ai_family = AF_UNSPEC; hints.ai_socktype = SOCK_STREAM; hints.ai_protocol = IPPROTO_TCP;
        addrinfo* results = nullptr;
        auto rc = getaddrinfo(ip.c_str(), port.c_str(), &hints, &results);
        if (rc != 0) { const int resolver_error = rc; stage(logs, "TCP_CONNECT_FAILED: getaddrinfo " + ip + " rc=" + std::to_string(resolver_error)); return INVALID_SOCKET; }
        SOCKET s = INVALID_SOCKET;
        int last_error = WSAEHOSTUNREACH;
        auto connect_started = steady_clock::now();
        const auto deadline = connect_started + milliseconds(timeout_ms);
        bool canceled = false;
        for (auto p = results; p; p = p->ai_next)
        {
            if ((cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) || (stop && stop->load())) { last_error = WSA_OPERATION_ABORTED; canceled = true; break; }
            s = socket(p->ai_family, p->ai_socktype, p->ai_protocol);
            if (s == INVALID_SOCKET) { last_error = WSAGetLastError(); continue; }

            u_long nonblocking = 1;
            if (ioctlsocket(s, FIONBIO, &nonblocking) == SOCKET_ERROR)
            {
                last_error = WSAGetLastError();
                closesocket(s); s = INVALID_SOCKET; continue;
            }

            bool connected = connect(s, p->ai_addr, static_cast<int>(p->ai_addrlen)) == 0;
            if (!connected)
            {
                const int connect_error = WSAGetLastError(); // Capture before any cleanup call can overwrite it.
                if (connect_error == WSAEWOULDBLOCK || connect_error == WSAEINPROGRESS || connect_error == WSAEALREADY)
                {
                    while (!connected)
                    {
                        if ((cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) || (stop && stop->load()))
                        {
                            last_error = WSA_OPERATION_ABORTED;
                            canceled = true;
                            closesocket(s);
                            s = INVALID_SOCKET;
                            break;
                        }

                        auto remaining = duration_cast<microseconds>(deadline - steady_clock::now());
                        if (remaining.count() <= 0)
                        {
                            last_error = WSAETIMEDOUT;
                            break;
                        }
                        // Keep the short wait only as a cancellation/race polling interval.
                        // A poll tick is not the overall TCP connection timeout.
                        if (cancel_event || stop) remaining = (std::min)(remaining, microseconds(25000));
                        fd_set writable; FD_ZERO(&writable); FD_SET(s, &writable);
                        fd_set exceptional; FD_ZERO(&exceptional); FD_SET(s, &exceptional);
                        timeval wait{};
                        wait.tv_sec = static_cast<long>(remaining.count() / 1000000);
                        wait.tv_usec = static_cast<long>(remaining.count() % 1000000);
                        const int selected = select(0, nullptr, &writable, &exceptional, &wait);
                        if ((cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) || (stop && stop->load()))
                        {
                            last_error = WSA_OPERATION_ABORTED;
                            canceled = true;
                            closesocket(s);
                            s = INVALID_SOCKET;
                            break;
                        }
                        if (selected == 0)
                        {
                            if (steady_clock::now() >= deadline)
                            {
                                last_error = WSAETIMEDOUT;
                                break;
                            }
                            continue;
                        }
                        else if (selected == SOCKET_ERROR) { last_error = WSAGetLastError(); break; }
                        else
                        {
                            int so_error = 0; int so_error_size = sizeof(so_error);
                            if (getsockopt(s, SOL_SOCKET, SO_ERROR, reinterpret_cast<char*>(&so_error), &so_error_size) == SOCKET_ERROR)
                            {
                                last_error = WSAGetLastError();
                                break;
                            }
                            else if (so_error != 0) last_error = so_error;
                            else connected = true;
                            if (!connected) break;
                        }
                    }
                }
                else last_error = connect_error;
            }

            if (connected)
            {
                nonblocking = 0;
                if (ioctlsocket(s, FIONBIO, &nonblocking) == SOCKET_ERROR)
                {
                    last_error = WSAGetLastError();
                    closesocket(s); s = INVALID_SOCKET; break;
                }
                DWORD io_timeout = socket_io_timeout_ms ? socket_io_timeout_ms : timeout_ms;
                if (setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char*>(&io_timeout), sizeof(io_timeout)) == SOCKET_ERROR)
                {
                    const int option_error = WSAGetLastError();
                    stage(logs, "SO_RCVTIMEO_SET_FAILED code=" + std::to_string(option_error));
                }
                if (setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, reinterpret_cast<const char*>(&io_timeout), sizeof(io_timeout)) == SOCKET_ERROR)
                {
                    const int option_error = WSAGetLastError();
                    stage(logs, "SO_SNDTIMEO_SET_FAILED code=" + std::to_string(option_error));
                }
                break;
            }

            closesocket(s); s = INVALID_SOCKET;
            if (canceled) break;
            if (steady_clock::now() >= deadline) { last_error = WSAETIMEDOUT; break; }
        }
        freeaddrinfo(results);
        auto connect_ms = duration_cast<milliseconds>(steady_clock::now() - connect_started).count();
        if (canceled) stage(logs, "TCP_CONNECT_CANCELED: code=" + std::to_string(last_error) + " (" + socket_error_name(last_error) + ") elapsed_ms=" + std::to_string(connect_ms));
        else if (s == INVALID_SOCKET) stage(logs, "TCP_CONNECT_FAILED: code=" + std::to_string(last_error) + " (" + socket_error_name(last_error) + ") elapsed_ms=" + std::to_string(connect_ms));
        else stage(logs, "TCP_CONNECT_OK: " + ip + ":" + port + " elapsed_ms=" + std::to_string(connect_ms));
        return s;
    }
    std::string ip_history_key(std::string const& purpose, std::string const& host, std::string const& port, std::string const& ip)
    {
        return purpose + "|" + lower_ascii(host) + "|" + port + "|" + ip;
    }
    void record_ip_tcp_result(std::string const& purpose, std::string const& host, std::string const& port, std::string const& ip, bool success, long long elapsed_ms, bool secure = false)
    {
        std::lock_guard<std::mutex> lock(ip_history_mutex);
        auto key = ip_history_key(purpose, host, port, ip);
        auto found = ip_history.find(key);
        if (found == ip_history.end() && ip_history.size() >= 4096) return;
        auto& item = found == ip_history.end() ? ip_history.emplace(std::move(key), IpHistory{}).first->second : found->second;
        if (success)
        {
            item.last_tcp_success = steady_clock::now();
            item.tcp_ms = elapsed_ms;
            item.tcp_failures = 0;
            item.penalty_until = {};
            if (secure) item.last_secure_success = item.last_tcp_success;
        }
        else
        {
            ++item.tcp_failures;
            const auto penalty_index = (std::min)(static_cast<size_t>(item.tcp_failures - 1), std::size(ip_failure_penalty) - 1);
            item.penalty_until = steady_clock::now() + ip_failure_penalty[penalty_index];
        }
    }
    std::vector<std::string> prioritize_ips(std::vector<std::string> const& candidates, std::string const& purpose, std::string const& host, std::string const& port, Windows::Data::Json::JsonArray const& logs)
    {
        auto ordered = candidates;
        std::unordered_map<std::string, IpHistory> snapshot;
        { std::lock_guard<std::mutex> lock(ip_history_mutex); for (auto const& ip : ordered) { auto found = ip_history.find(ip_history_key(purpose, host, port, ip)); if (found != ip_history.end()) snapshot.emplace(ip, found->second); } }
        const auto now = steady_clock::now();
        std::stable_sort(ordered.begin(), ordered.end(), [&](std::string const& a, std::string const& b)
        {
            const auto ai = snapshot.find(a), bi = snapshot.find(b);
            const IpHistory empty{};
            const auto& x = ai == snapshot.end() ? empty : ai->second;
            const auto& y = bi == snapshot.end() ? empty : bi->second;
            const bool x_penalized = x.penalty_until > now, y_penalized = y.penalty_until > now;
            if (x_penalized != y_penalized) return !x_penalized;
            const bool x_secure = x.last_secure_success != steady_clock::time_point{} && now - x.last_secure_success <= secure_ip_freshness;
            const bool y_secure = y.last_secure_success != steady_clock::time_point{} && now - y.last_secure_success <= secure_ip_freshness;
            if (x_secure != y_secure) return x_secure;
            if (x_secure && x.last_secure_success != y.last_secure_success) return x.last_secure_success > y.last_secure_success;
            const bool x_tcp = x.last_tcp_success != steady_clock::time_point{} && now - x.last_tcp_success <= tcp_ip_freshness;
            const bool y_tcp = y.last_tcp_success != steady_clock::time_point{} && now - y.last_tcp_success <= tcp_ip_freshness;
            if (x_tcp != y_tcp) return x_tcp;
            if (x_tcp && x.last_tcp_success != y.last_tcp_success) return x.last_tcp_success > y.last_tcp_success;
            if (x.tcp_ms >= 0 && y.tcp_ms >= 0 && x.tcp_ms != y.tcp_ms) return x.tcp_ms < y.tcp_ms;
            return x.tcp_failures < y.tcp_failures;
        });
        stage(logs, "IP_CANDIDATE_ORDER purpose=" + purpose + " host=" + host + " list=" + format_ip_list(ordered));
        return ordered;
    }
    bool acquire_global_connect_slot()
    {
        int active = active_connect_attempts.load();
        while (active < max_global_connect_attempts)
            if (active_connect_attempts.compare_exchange_weak(active, active + 1)) return true;
        return false;
    }
    struct ConnectRaceResult { SOCKET socket = INVALID_SOCKET; std::string ip; long long elapsed_ms = 0; bool canceled = false; };
    ConnectRaceResult connect_race(std::vector<std::string> const& candidates, std::unordered_set<std::string> const& excluded, std::string const& port, std::string const& purpose, std::string const& tls_host, Windows::Data::Json::JsonArray const& logs, HANDLE cancel_event = nullptr, uint32_t socket_io_timeout_ms = static_cast<uint32_t>(single_connect_timeout.count()))
    {
        struct SharedState
        {
            std::mutex mutex;
            std::condition_variable cv;
            std::atomic<bool> stop{ false };
            size_t next = 0;
            int active = 0;
            bool winner = false, early_failure = false, canceled = false;
            SOCKET socket = INVALID_SOCKET;
            std::string ip;
            long long elapsed_ms = 0;
            steady_clock::time_point next_launch{};
            std::vector<std::string> deferred_logs, started_ips, failed_ips, canceled_ips;
        } state;
        auto ordered = prioritize_ips(candidates, purpose, tls_host, port, logs);
        ordered.erase(std::remove_if(ordered.begin(), ordered.end(), [&](std::string const& ip) { return excluded.count(ip) != 0; }), ordered.end());
        const auto started = steady_clock::now();
        state.next_launch = started;
        std::vector<std::thread> attempts;
        while (true)
        {
            std::string ip;
            {
                std::unique_lock<std::mutex> lock(state.mutex);
                if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { state.canceled = true; state.stop.store(true); }
                if (state.winner || state.canceled) break;
                if (state.next >= ordered.size() && state.active == 0) break;
                const auto now = steady_clock::now();
                const bool stagger_elapsed = now >= state.next_launch;
                if (state.active < max_parallel_connects_per_request && state.next < ordered.size() &&
                    (state.active == 0 || stagger_elapsed || state.early_failure) && acquire_global_connect_slot())
                {
                    ip = ordered[state.next++];
                    ++state.active;
                    state.started_ips.push_back(ip);
                    state.early_failure = false;
                    state.next_launch = now + connect_stagger;
                }
                else
                {
                    state.cv.wait_for(lock, milliseconds(25));
                    continue;
                }
            }
            stage(logs, "TCP_RACE_ATTEMPT_START purpose=" + purpose + " ip=" + ip);
            try
            {
                attempts.emplace_back([&state, cancel_event, socket_io_timeout_ms, ip, port, purpose, tls_host]()
                {
                    bool apartment_initialized = false;
                    try { winrt::init_apartment(winrt::apartment_type::multi_threaded); apartment_initialized = true; } catch (...) {}
                    Windows::Data::Json::JsonArray attempt_logs;
                    const auto attempt_started = steady_clock::now();
                    SOCKET connected = INVALID_SOCKET;
                    WSADATA wsa{};
                    const int wsa_result = WSAStartup(MAKEWORD(2, 2), &wsa);
                    if (wsa_result == 0)
                    {
                        try { connected = connect_ip(ip, port, attempt_logs, static_cast<uint32_t>(single_connect_timeout.count()), cancel_event, &state.stop, socket_io_timeout_ms); }
                        catch (...) {}
                        WSACleanup();
                    }
                    else stage(attempt_logs, "TCP_RACE_WSA_STARTUP_FAILED rc=" + std::to_string(wsa_result));
                    const auto elapsed = duration_cast<milliseconds>(steady_clock::now() - attempt_started).count();
                    const bool user_canceled = cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0;
                    std::vector<std::string> attempt_messages;
                    for (auto const& message : attempt_logs) attempt_messages.push_back(utf8(message.GetString()));
                    if (apartment_initialized) winrt::uninit_apartment();
                    if (connected != INVALID_SOCKET) record_ip_tcp_result(purpose, tls_host, port, ip, true, elapsed);
                    else if (!state.stop.load() && !user_canceled) record_ip_tcp_result(purpose, tls_host, port, ip, false, elapsed);
                    {
                        std::lock_guard<std::mutex> lock(state.mutex);
                        state.deferred_logs.insert(state.deferred_logs.end(), attempt_messages.begin(), attempt_messages.end());
                        if (connected == INVALID_SOCKET)
                        {
                            if (user_canceled || state.stop.load()) state.canceled_ips.push_back(ip);
                            else state.failed_ips.push_back(ip);
                        }
                        --state.active;
                        --active_connect_attempts;
                        if (connected != INVALID_SOCKET && !state.winner && !user_canceled)
                        {
                            state.winner = true;
                            state.socket = connected;
                            state.ip = ip;
                            state.elapsed_ms = elapsed;
                            state.stop.store(true);
                            state.deferred_logs.push_back("TCP_RACE_WINNER purpose=" + purpose + " ip=" + ip + " elapsed_ms=" + std::to_string(elapsed));
                        }
                        else
                        {
                            if (connected != INVALID_SOCKET) { state.canceled_ips.push_back(ip); closesocket(connected); }
                            if (!state.winner && !user_canceled && !state.stop.load()) state.early_failure = true;
                        }
                    }
                    state.cv.notify_all();
                });
            }
            catch (...)
            {
                --active_connect_attempts;
                { std::lock_guard<std::mutex> lock(state.mutex); --state.active; state.failed_ips.push_back(ip); state.early_failure = true; }
                state.cv.notify_all();
            }
        }
        state.stop.store(true);
        state.cv.notify_all();
        for (auto& attempt : attempts) if (attempt.joinable()) attempt.join();
        for (auto const& message : state.deferred_logs) stage(logs, message);
        stage(logs, "TCP_RACE_SUMMARY purpose=" + purpose + " started=" + format_ip_list(state.started_ips) + " failed=" + format_ip_list(state.failed_ips) + " canceled=" + format_ip_list(state.canceled_ips) + " global_active=" + std::to_string(active_connect_attempts.load()));
        if (state.canceled) stage(logs, "TCP_RACE_CANCELED purpose=" + purpose);
        if (state.socket == INVALID_SOCKET) stage(logs, "TCP_RACE_FAILED purpose=" + purpose);
        return { state.socket, state.ip, state.elapsed_ms, state.canceled };
    }
    bool write_all(SSL* ssl, std::string const& data, HANDLE cancel_event)
    {
        size_t off = 0; while (off < data.size()) { if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) return false; int n = SSL_write(ssl, data.data() + off, static_cast<int>(data.size() - off)); if (n <= 0) return false; off += static_cast<size_t>(n); } return true;
    }
    std::string read_all(SSL* ssl)
    {
        std::string out; char buf[8192]; for (;;) { int n = SSL_read(ssl, buf, sizeof(buf)); if (n > 0) out.append(buf, n); else { int e = SSL_get_error(ssl, n); if (e == SSL_ERROR_ZERO_RETURN || (e == SSL_ERROR_SYSCALL && n == 0)) break; if (e == SSL_ERROR_WANT_READ || e == SSL_ERROR_WANT_WRITE) continue; break; } if (out.size() > 2 * 1024 * 1024) break; } return out;
    }
    SSL_CTX* make_context(Windows::Data::Json::JsonArray const& logs)
    {
        SSL_CTX* ctx = SSL_CTX_new(TLS_client_method()); if (!ctx) return nullptr;
        SSL_CTX_set_verify(ctx, SSL_VERIFY_PEER, nullptr);
        // UWP OpenSSL is built with stdio disabled. Read the packaged public roots
        // through WinRT storage, then parse them from a memory BIO.
        std::string pem;
        try
        {
            auto file = Windows::ApplicationModel::Package::Current().InstalledLocation().GetFileAsync(L"cacert.pem").get();
            pem = utf8(Windows::Storage::FileIO::ReadTextAsync(file).get());
        }
        catch (hresult_error const& e)
        {
            stage(logs, "CERT_STORE_INIT_FAILED: packaged cacert.pem unavailable: " + utf8(e.message()));
            SSL_CTX_free(ctx); return nullptr;
        }
        if (pem.empty()) { stage(logs, "CERT_STORE_INIT_FAILED: packaged cacert.pem is empty"); SSL_CTX_free(ctx); return nullptr; }
        BIO* input = BIO_new_mem_buf(pem.data(), static_cast<int>(pem.size()));
        X509_STORE* store = SSL_CTX_get_cert_store(ctx);
        STACK_OF(X509_INFO)* certs = input ? PEM_X509_INFO_read_bio(input, nullptr, nullptr, nullptr) : nullptr;
        int loaded = 0;
        if (certs)
        {
            for (int i = 0; i < sk_X509_INFO_num(certs); ++i)
            {
                X509_INFO* info = sk_X509_INFO_value(certs, i);
                if (info && info->x509 && X509_STORE_add_cert(store, info->x509) == 1) ++loaded;
                else if (info && info->x509) { sk_X509_INFO_pop_free(certs, X509_INFO_free); if (input) BIO_free(input); SSL_CTX_free(ctx); stage(logs, "CERT_STORE_INIT_FAILED: unable to add a PEM root certificate"); return nullptr; }
            }
            sk_X509_INFO_pop_free(certs, X509_INFO_free);
        }
        if (input) BIO_free(input);
        if (loaded == 0) { ERR_clear_error(); stage(logs, "CERT_STORE_INIT_FAILED: no PEM root certificates were parsed"); SSL_CTX_free(ctx); return nullptr; }
        stage(logs, "CERT_STORE_INIT=OK roots=" + std::to_string(loaded));
        return ctx;
    }
    SSL* handshake(SSL_CTX* ctx, SOCKET s, std::string const& verify_host, std::string const& ech_config, bool ech, Windows::Data::Json::JsonArray const& logs, std::string* failure_reason = nullptr, char const* ech_phase = "ECH")
    {
        if (failure_reason) *failure_reason = ech ? "ECH_TLS_HANDSHAKE_FAILED" : "TLS_HANDSHAKE_FAILED";
        SSL* ssl = SSL_new(ctx); if (!ssl) return nullptr;
        SSL_set_fd(ssl, static_cast<int>(s));
        if (SSL_set_tlsext_host_name(ssl, verify_host.c_str()) != 1) { stage(logs, "TLS_SNI_SETUP_FAILED host=" + verify_host); SSL_free(ssl); return nullptr; }
        stage(logs, "TLS_SNI_HOST=" + verify_host);
        if (SSL_set1_dnsname(ssl, verify_host.c_str()) != 1) { stage(logs, "TLS_HOSTNAME_VERIFY_SETUP_FAILED"); SSL_free(ssl); return nullptr; }
        stage(logs, "TLS_CERTIFICATE_HOSTNAME=" + verify_host);
        if (ech)
        {
            SSL_set_min_proto_version(ssl, TLS1_3_VERSION);
            if (SSL_set1_ech_config_list(ssl, reinterpret_cast<const unsigned char*>(ech_config.data()), ech_config.size()) != 1) { stage(logs, "ECH_CONFIG_APPLY_FAILED"); SSL_free(ssl); return nullptr; }
            if (SSL_ech_set1_server_names(ssl, verify_host.c_str(), nullptr, 0) != 1)
            {
                unsigned long err = ERR_get_error(); char message[256]{}; ERR_error_string_n(err, message, sizeof(message));
                stage(logs, std::string("ECH_SERVER_NAMES_SETUP_FAILED: ") + (err ? message : "OpenSSL error queue empty"));
                if (failure_reason) *failure_reason = "ECH_SETUP_FAILED";
                SSL_free(ssl); return nullptr;
            }
            stage(logs, "ECH_SERVER_NAMES_SETUP=OK inner_sni=" + verify_host + "; outer_sni=OpenSSL automatic selection");
        }
        auto start = steady_clock::now();
        const int connect_ret = SSL_connect(ssl);
        if (connect_ret != 1)
        {
            bool ech_required_error = false;
            const int tls_error = log_tls_failure(ssl, connect_ret, logs, "TLS_CONNECT_FAILED", &ech_required_error);
            auto ech_status = SSL_ECH_STATUS_NOT_TRIED;
            if (ech) ech_status = log_ech_status(ssl, logs, "ECH_HANDSHAKE_FAILURE_STATUS");
            const bool ech_rejected = ech && (ech_status == SSL_ECH_STATUS_FAILED_ECH || ech_required_error);
            if (failure_reason)
            {
                *failure_reason = ech_rejected
                    ? "ECH_CONFIG_REJECTED"
                    : ech ? "ECH_TLS_HANDSHAKE_FAILED" : "TLS_HANDSHAKE_FAILED";
            }
            if (ech_rejected)
                stage(logs, std::string("ECH_CONFIG_REJECTED reason=") + (ech_status == SSL_ECH_STATUS_FAILED_ECH ? "SSL_ECH_STATUS_FAILED_ECH" : "OPENSSL_ECH_REQUIRED_ERROR"));
            auto verify = SSL_get_verify_result(ssl);
            if (verify != X509_V_OK)
            {
                stage(logs, "CERT_CHAIN_VERIFY_FAILED code=" + std::to_string(verify));
                auto peer = SSL_get1_peer_certificate(ssl);
                bool hostname_ok = peer && X509_check_host(peer, verify_host.c_str(), verify_host.size(), 0, nullptr) == 1;
                stage(logs, hostname_ok ? "CERT_HOSTNAME_VERIFY=OK" : peer ? "CERT_HOSTNAME_VERIFY_FAILED" : "CERT_HOSTNAME_VERIFY=不可获取（服务端未提供证书）");
                if (peer) X509_free(peer);
            }
            stage(logs, std::string(ech ? "ECH_TLS_HANDSHAKE_FAILED" : "TLS_HANDSHAKE_FAILED") + " category=" + ssl_error_name(tls_error)); SSL_free(ssl); return nullptr;
        }
        auto verify = SSL_get_verify_result(ssl);
        X509* peer = SSL_get1_peer_certificate(ssl);
        bool hostname_ok = peer && X509_check_host(peer, verify_host.c_str(), verify_host.size(), 0, nullptr) == 1;
        stage(logs, "TLS_HANDSHAKE_OK protocol=" + std::string(SSL_get_version(ssl)) + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - start).count()));
        stage(logs, verify == X509_V_OK ? "CERT_CHAIN_VERIFY=OK" : "CERT_CHAIN_VERIFY_FAILED code=" + std::to_string(verify));
        stage(logs, hostname_ok ? "CERT_HOSTNAME_VERIFY=OK" : "CERT_HOSTNAME_VERIFY_FAILED");
        if (peer) X509_free(peer);
        if (verify != X509_V_OK || !hostname_ok) { if (failure_reason) *failure_reason = "CERTIFICATE_VERIFICATION_FAILED"; SSL_free(ssl); return nullptr; }
        if (ech)
        {
            auto status = log_ech_status(ssl, logs, std::string(ech_phase) + "_ECH_STATUS");
            if (status != SSL_ECH_STATUS_SUCCESS) { stage(logs, "ECH_NEGOTIATION_FAILED: refusing non-ECH success"); if (failure_reason) *failure_reason = status == SSL_ECH_STATUS_FAILED_ECH ? "ECH_CONFIG_REJECTED" : "ECH_NEGOTIATION_FAILED"; if (status == SSL_ECH_STATUS_FAILED_ECH) stage(logs, "ECH_CONFIG_REJECTED reason=SSL_ECH_STATUS_FAILED_ECH"); SSL_free(ssl); return nullptr; }
        }
        return ssl;
    }
    std::string bootstrap_ech_config_network(SSL_CTX* ctx, std::vector<std::string>& bootstrap_ips, Windows::Data::Json::JsonArray const& logs)
    {
        ensure_ech_cache_loaded(ctx, logs);
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            if (!cached_ech_config.empty() && steady_clock::now() - ech_config_created < milliseconds(ech_config_cache_ttl_ms))
            {
                stage(logs, "ECH_CONFIG_CACHE=hit bytes=" + std::to_string(cached_ech_config.size()));
                return cached_ech_config;
            }
        }
        std::string stale_config;
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            const auto age = steady_clock::now() - ech_config_created;
            if (!cached_ech_config.empty() && age < milliseconds(ech_config_cache_stale_limit_ms))
            {
                stale_config = cached_ech_config;
                if (steady_clock::now() < ech_refresh_retry_after)
                {
                    stage(logs, "ECH_CONFIG_CACHE=stale_during_refresh_backoff");
                    return stale_config;
                }
            }
        }
        if (bootstrap_ips.empty()) bootstrap_ips = discover_cloudflare_ips(logs);
        // Bootstrap: use filtered system DNS results or the Android-compatible built-in fallback.
        std::unordered_set<std::string> excluded;
        while (true)
        {
            auto attempt_started = steady_clock::now();
            auto race = connect_race(bootstrap_ips, excluded, "443", "ECH_BOOTSTRAP", "cloudflare-ech.com", logs, nullptr);
            if (race.socket == INVALID_SOCKET) break;
            const auto ip = race.ip;
            excluded.insert(ip);
            stage(logs, "ECH_BOOTSTRAP_ATTEMPT address=" + ip);
            SOCKET s = race.socket;
            SSL* ssl = SSL_new(ctx); if (!ssl) { closesocket(s); continue; }
            SSL_set_fd(ssl, static_cast<int>(s)); SSL_set_tlsext_host_name(ssl, "cloudflare-ech.com");
            if (SSL_set1_dnsname(ssl, "cloudflare-ech.com") != 1) { SSL_free(ssl); closesocket(s); continue; }
            SSL_set_options(ssl, SSL_OP_ECH_GREASE);
            SSL_set_min_proto_version(ssl, TLS1_3_VERSION);
            const int connect_ret = SSL_connect(ssl);
            if (connect_ret == 1 && SSL_get_verify_result(ssl) == X509_V_OK)
            {
                auto ech_status = log_ech_status(ssl, logs, "ECH_BOOTSTRAP_GREASE_STATUS");
                unsigned char* config = nullptr; size_t len = 0;
                int ok = ech_status == SSL_ECH_STATUS_SUCCESS ? 0 : SSL_ech_get1_retry_config(ssl, &config, &len);
                if (ok == 1 && config && len) { std::string result(reinterpret_cast<char*>(config), len); OPENSSL_free(config); SSL_free(ssl); closesocket(s); const auto fetched_utc_ms = utc_now_ms(); { std::lock_guard<std::mutex> lock(cache_mutex); cached_ech_config = result; ech_config_created = steady_clock::now(); ech_refresh_retry_after = {}; ech_disk_loaded = true; ++ech_config_generation; } persist_ech_cache(result, fetched_utc_ms, logs); record_ip_tcp_result("ECH_BOOTSTRAP", "cloudflare-ech.com", "443", ip, true, race.elapsed_ms, true); stage(logs, "ECH_RETRY_CONFIG=obtained bytes=" + std::to_string(len) + " bootstrap_ip=" + ip + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - attempt_started).count())); return result; }
                if (config) OPENSSL_free(config);
                stage(logs, "ECH_BOOTSTRAP_ATTEMPT_FAILED address=" + ip + " phase=ECH_RETRY_CONFIG");
            }
            else if (connect_ret != 1)
            {
                log_tls_failure(ssl, connect_ret, logs, "ECH_BOOTSTRAP_TLS_FAILED");
                stage(logs, "ECH_BOOTSTRAP_ATTEMPT_FAILED address=" + ip + " phase=TLS elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - attempt_started).count()));
            }
            else stage(logs, "ECH_BOOTSTRAP_ATTEMPT_FAILED address=" + ip + " phase=CERTIFICATE_VERIFY elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - attempt_started).count()));
            SSL_free(ssl); closesocket(s);
        }
        stage(logs, "ECH_RETRY_CONFIG_FAILED: all bootstrap endpoints failed");
        if (!stale_config.empty())
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            ech_refresh_retry_after = steady_clock::now() + ech_config_refresh_backoff;
            stage(logs, "ECH_CONFIG_CACHE=stale_if_error age_days=" + std::to_string(duration_cast<hours>(steady_clock::now() - ech_config_created).count() / 24));
            return stale_config;
        }
        return {};
    }
    std::string bootstrap_ech_config(SSL_CTX* ctx, std::vector<std::string>& bootstrap_ips, Windows::Data::Json::JsonArray const& logs)
    {
        ensure_ech_cache_loaded(ctx, logs);
        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            if (!cached_ech_config.empty() && steady_clock::now() - ech_config_created < milliseconds(ech_config_cache_ttl_ms)) return cached_ech_config;
        }
        std::shared_future<std::string> future;
        std::shared_ptr<std::promise<std::string>> leader;
        {
            std::lock_guard<std::mutex> lock(ech_fetch_mutex);
            if (ech_fetch_future.valid() && ech_fetch_future.wait_for(milliseconds(0)) == std::future_status::timeout) future = ech_fetch_future;
            else
            {
                leader = std::make_shared<std::promise<std::string>>();
                future = leader->get_future().share();
                ech_fetch_promise = leader;
                ech_fetch_future = future;
            }
        }
        if (!leader)
        {
            stage(logs, "ECH_CONFIG_FETCH_JOINED");
            if (future.wait_for(target_refresh_wait) != std::future_status::ready) { stage(logs, "ECH_CONFIG_FETCH_WAIT=TIMEOUT"); return {}; }
            return future.get();
        }
        std::string result;
        try { result = bootstrap_ech_config_network(ctx, bootstrap_ips, logs); }
        catch (hresult_error const& e) { stage(logs, "ECH_CONFIG_FETCH_FAILED=" + utf8(e.message())); }
        catch (std::exception const& e) { stage(logs, std::string("ECH_CONFIG_FETCH_FAILED=") + e.what()); }
        catch (...) { stage(logs, "ECH_CONFIG_FETCH_FAILED=unknown"); }
        try { leader->set_value(result); } catch (...) {}
        {
            std::lock_guard<std::mutex> lock(ech_fetch_mutex);
            if (ech_fetch_promise == leader) { ech_fetch_promise.reset(); ech_fetch_future = {}; }
        }
        return result;
    }
    std::vector<std::string> query_doh(SSL_CTX* ctx, std::string const& config, std::string const& host, std::vector<std::string> const& bootstrap_ips, Windows::Data::Json::JsonArray const& logs, bool* ech_config_rejected = nullptr, std::string* ech_config_rejection_reason = nullptr, uint64_t refresh_id = 0)
    {
        const auto doh_started = steady_clock::now();
        std::string final_doh_failure = "TCP";
        stage(logs, "DOH_OVER_ECH=START hostname=" + host);
        stage(logs, "DOH_BOOTSTRAP_CANDIDATES task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=cloudflare-dns.com addresses=" + format_ip_list(bootstrap_ips));
        std::unordered_set<std::string> excluded;
        size_t endpoint_attempt = 0;
        while (true)
        {
            auto race = connect_race(bootstrap_ips, excluded, "443", "DOH_ECH", "cloudflare-dns.com", logs, nullptr);
            if (race.socket == INVALID_SOCKET) break;
            const auto ip = race.ip;
            ++endpoint_attempt;
            excluded.insert(ip);
            SOCKET s = race.socket;
            stage(logs, "DOH_ENDPOINT_ATTEMPT task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=" + ip + " index=" + std::to_string(endpoint_attempt) + " TCP_elapsed_ms=" + std::to_string(race.elapsed_ms));
            std::string handshake_failure;
            const auto tls_started = steady_clock::now();
            SSL* ssl = handshake(ctx, s, "cloudflare-dns.com", config, true, logs, &handshake_failure, "DOH");
            const auto tls_elapsed_ms = duration_cast<milliseconds>(steady_clock::now() - tls_started).count();
            if (!ssl) { if (ech_config_rejected && is_ech_config_rejection(handshake_failure)) { *ech_config_rejected = true; if (ech_config_rejection_reason && ech_config_rejection_reason->empty()) *ech_config_rejection_reason = handshake_failure; stage(logs, "ECH_CONFIG_REFRESH_TRIGGER source=DOH host=" + host + " reason=" + handshake_failure); } final_doh_failure = handshake_failure.empty() ? "TLS_OR_ECH_HANDSHAKE" : handshake_failure; stage(logs, "DOH_TLS_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=" + ip + " result=failed failure=" + final_doh_failure + " elapsed_ms=" + std::to_string(tls_elapsed_ms)); stage(logs, "DOH_STAGE=" + handshake_failure + " endpoint=" + ip); closesocket(s); continue; }
            stage(logs, "DOH_TLS_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=" + ip + " result=success elapsed_ms=" + std::to_string(tls_elapsed_ms) + " certificate=verified ech=accepted");
            record_ip_tcp_result("DOH_ECH", "cloudflare-dns.com", "443", ip, true, race.elapsed_ms, true);
            std::string req = "GET /dns-query?name=" + host + "&type=A HTTP/1.1\r\nHost: cloudflare-dns.com\r\nAccept: application/dns-json\r\nConnection: close\r\n\r\n";
            const auto http_started = steady_clock::now();
            if (!write_all(ssl, req, nullptr)) { final_doh_failure = "HTTP_REQUEST_WRITE"; stage(logs, "DOH_STAGE=HTTP_REQUEST_WRITE_FAILED endpoint=" + std::string(ip) + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - http_started).count())); SSL_free(ssl); closesocket(s); continue; }
            auto raw = read_all(ssl); SSL_free(ssl); closesocket(s);
            const auto http_elapsed_ms = duration_cast<milliseconds>(steady_clock::now() - http_started).count();
            if (raw.empty()) { final_doh_failure = "HTTP_RESPONSE_EMPTY"; stage(logs, "DOH_STAGE=HTTP_RESPONSE_EMPTY endpoint=" + std::string(ip) + " elapsed_ms=" + std::to_string(http_elapsed_ms)); continue; }
            auto split = raw.find("\r\n\r\n"); if (split == std::string::npos) { final_doh_failure = "HTTP_RESPONSE_MALFORMED"; stage(logs, "DOH_STAGE=HTTP_RESPONSE_MALFORMED endpoint=" + std::string(ip) + " raw_bytes=" + std::to_string(raw.size()) + " elapsed_ms=" + std::to_string(http_elapsed_ms)); continue; }
            auto headers = raw.substr(0, split);
            auto body = raw.substr(split + 4);
            auto lower_headers = lower_ascii(headers);
            if (lower_headers.find("transfer-encoding: chunked") != std::string::npos)
            {
                try { body = decode_chunked(body); }
                catch (hresult_error const&) { final_doh_failure = "HTTP_CHUNKED_RESPONSE_MALFORMED"; stage(logs, "DOH_STAGE=HTTP_CHUNKED_RESPONSE_MALFORMED endpoint=" + std::string(ip)); continue; }
            }
            std::smatch http_status;
            if (!std::regex_search(headers, http_status, std::regex("^HTTP/1\\.[01] ([0-9]{3})"))) { final_doh_failure = "HTTP_STATUS_UNPARSED"; stage(logs, "DOH_STAGE=HTTP_STATUS_UNPARSED endpoint=" + std::string(ip)); continue; }
            const int status_code = std::stoi(http_status[1].str());
            stage(logs, "DOH_HTTP_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=" + ip + " status=" + std::to_string(status_code) + " raw_bytes=" + std::to_string(raw.size()) + " body_bytes=" + std::to_string(body.size()) + " elapsed_ms=" + std::to_string(http_elapsed_ms));
            if (status_code < 200 || status_code >= 300) { final_doh_failure = "HTTP_STATUS_" + std::to_string(status_code); stage(logs, "DOH_STAGE=HTTP_STATUS_FAILED code=" + std::to_string(status_code)); continue; }
            const auto dns_parse_started = steady_clock::now();
            try
            {
                auto json = Windows::Data::Json::JsonObject::Parse(to_hstring(body));
                if (!json.HasKey(L"Status") || json.GetNamedNumber(L"Status", -1) != 0) { const auto dns_status = json.HasKey(L"Status") ? std::to_string(static_cast<int>(json.GetNamedNumber(L"Status"))) : std::string("missing"); final_doh_failure = "DNS_STATUS_" + dns_status; stage(logs, "DOH_STAGE=DNS_RESPONSE_ERROR status=" + dns_status + " parse_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - dns_parse_started).count())); continue; }
                if (!json.HasKey(L"Answer")) { final_doh_failure = "DNS_ANSWER_MISSING"; stage(logs, "DOH_STAGE=DNS_NO_A_RECORD (valid DNS response, Answer absent) parse_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - dns_parse_started).count())); continue; }
                auto answers = json.GetNamedArray(L"Answer");
                std::vector<std::string> all_a_records;
                std::vector<std::string> target_ips;
                for (auto const& answer : answers)
                {
                    auto item = answer.GetObject();
                    if (!item.HasKey(L"type") || item.GetNamedNumber(L"type", 0) != 1 || !item.HasKey(L"data")) continue;
                    auto result = utf8(item.GetNamedString(L"data"));
                    IN_ADDR parsed{};
                    if (InetPtonA(AF_INET, result.c_str(), &parsed) != 1) continue;
                    if (std::find(all_a_records.begin(), all_a_records.end(), result) == all_a_records.end()) all_a_records.push_back(result);
                    if (is_cloudflare_ipv4(result) && std::find(target_ips.begin(), target_ips.end(), result) == target_ips.end()) target_ips.push_back(result);
                }
                stage(logs, "DOH_DNS_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " endpoint=" + ip + " status=0 all_a_records=" + format_ip_list(all_a_records) + " cloudflare_filtered=" + format_ip_list(target_ips) + " parse_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - dns_parse_started).count()));
                stage(logs, "DOH_A_RECORDS host=" + host + " all=" + format_ip_list(all_a_records) + "; Cloudflare-filtered=" + format_ip_list(target_ips));
                if (target_ips.empty())
                {
                    final_doh_failure = all_a_records.empty() ? "DNS_NO_IPV4_A_RECORD" : "DNS_NO_ALLOWED_CLOUDFLARE_ADDRESS";
                    stage(logs, all_a_records.empty() ? "DOH_STAGE=DNS_NO_A_RECORD (valid DNS response, no IPv4 A answer)" : "DOH_STAGE=DNS_A_RECORDS_REJECTED (no address in configured Cloudflare CIDRs)");
                    continue;
                }
                stage(logs, "TARGET_IP_CACHE_LIST=" + format_ip_list(target_ips) + " source=DoH ECH");
                stage(logs, "DOH_OVER_ECH_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " result=success endpoint=" + ip + " target_ips=" + format_ip_list(target_ips) + " total_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - doh_started).count()));
                return target_ips;
            }
            catch (hresult_error const&) { final_doh_failure = "DNS_JSON_PARSE_OR_SCHEMA"; stage(logs, "DOH_STAGE=JSON_PARSE_OR_SCHEMA_FAILED parse_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - dns_parse_started).count())); continue; }
        }
        stage(logs, "DOH_OVER_ECH_FAILED: all bootstrap endpoints exhausted; see per-stage failure records");
        stage(logs, "DOH_OVER_ECH_RESULT task_id=" + std::to_string(refresh_id) + " host=" + host + " result=failed final_stage=" + final_doh_failure + " endpoints_attempted=" + std::to_string(endpoint_attempt) + " total_elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - doh_started).count()));
        return {};
    }
    RefreshResult perform_target_refresh(std::string const& host, std::string const& config, uint64_t refresh_id, Windows::Data::Json::JsonArray const& logs)
    {
        RefreshResult result;
        result.refresh_id = refresh_id;
        const auto refresh_started = steady_clock::now();
        stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=START");
        WSADATA wsa{};
        const int startup = WSAStartup(MAKEWORD(2, 2), &wsa);
        if (startup != 0)
        {
            result.error = "WSAStartup failed rc=" + std::to_string(startup);
            stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=SOCKET_STARTUP result=failed rc=" + std::to_string(startup));
        }
        else
        {
            SSL_CTX* ctx = nullptr;
            try
            {
                ctx = make_context(logs);
                if (!ctx) result.error = "OpenSSL trust store unavailable for DoH refresh";
                else
                {
                    const auto bootstrap_started = steady_clock::now();
                    auto bootstrap_ips = discover_cloudflare_ips(logs);
                    stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=BOOTSTRAP_DISCOVERY candidates=" + format_ip_list(bootstrap_ips) + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - bootstrap_started).count()));
                    result.ips = query_doh(ctx, config, host, bootstrap_ips, logs, &result.ech_config_rejected, &result.ech_config_rejection_reason, refresh_id);
                    result.success = !result.ips.empty();
                    if (!result.success) result.error = "DoH over ECH returned no valid target addresses";
                    else update_target_cache(host, result.ips, logs);
                }
            }
            catch (hresult_error const& e) { result.error = utf8(e.message()); stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " exception=hresult_error message=" + escape_diagnostic(result.error)); }
            catch (std::exception const& e) { result.error = e.what(); stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " exception=std::exception message=" + escape_diagnostic(result.error)); }
            catch (...) { result.error = "unknown DoH refresh exception"; stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " exception=unknown"); }
            if (ctx) SSL_CTX_free(ctx);
            WSACleanup();
        }
        stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=COMPLETE result=" + (result.success ? std::string("success") : std::string("failed")) + " final_stage=" + (result.success ? std::string("COMPLETE") : (result.ech_config_rejected ? std::string("ECH_NEGOTIATION_REJECTED") : std::string("DOH_RESOLUTION"))) + " target_ips=" + format_ip_list(result.ips) + " error=" + escape_diagnostic(result.error) + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - refresh_started).count()));
        return result;
    }
    void capture_refresh_diagnostics(RefreshResult& result, Windows::Data::Json::JsonArray const& logs, std::string const& host, bool emit_failure_to_debug_output)
    {
        result.diagnostics.clear();
        for (auto const& entry : logs)
        {
            const auto line = "TARGET_IP_REFRESH_TASK id=" + std::to_string(result.refresh_id) + " host=" + host + " " + utf8(entry.GetString());
            result.diagnostics.push_back(line);
            if (emit_failure_to_debug_output && !result.success)
            {
#if defined(BANGUMI_DEBUG_OUTPUT)
                const auto debug_line = "[Bangumi.ECH.Refresh] " + line + "\r\n";
                OutputDebugStringA(debug_line.c_str());
#endif
            }
        }
    }
    void append_refresh_diagnostics(Windows::Data::Json::JsonArray const& logs, RefreshResult const& result)
    {
        for (auto const& line : result.diagnostics) stage(logs, line);
    }
    void target_refresh_worker_loop()
    {
        bool apartment_initialized = false;
        try { winrt::init_apartment(winrt::apartment_type::multi_threaded); apartment_initialized = true; } catch (...) {}
        for (;;)
        {
            RefreshJob job;
            {
                std::unique_lock<std::mutex> lock(refresh_mutex);
                refresh_cv.wait(lock, [] { return refresh_worker_stopping || !refresh_queue.empty(); });
                if (refresh_worker_stopping && refresh_queue.empty())
                {
                    lock.unlock();
                    if (apartment_initialized) winrt::uninit_apartment();
                    return;
                }
                job = std::move(refresh_queue.front());
                refresh_queue.pop();
            }
            RefreshResult result;
            result.refresh_id = job.refresh_id;
            Windows::Data::Json::JsonArray logs;
            try { result = perform_target_refresh(job.host, job.config, job.refresh_id, logs); }
            catch (hresult_error const& e) { result.error = utf8(e.message()); stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(job.refresh_id) + " host=" + job.host + " phase=WORKER_EXCEPTION type=hresult_error message=" + escape_diagnostic(result.error)); }
            catch (std::exception const& e) { result.error = e.what(); stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(job.refresh_id) + " host=" + job.host + " phase=WORKER_EXCEPTION type=std::exception message=" + escape_diagnostic(result.error)); }
            catch (...) { result.error = "unknown refresh worker exception"; stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(job.refresh_id) + " host=" + job.host + " phase=WORKER_EXCEPTION type=unknown"); }
            result.refresh_id = job.refresh_id;
            capture_refresh_diagnostics(result, logs, job.host, job.background);
            {
                std::lock_guard<std::mutex> lock(refresh_mutex);
                if (result.success)
                {
                    refresh_failures.erase(job.host);
                    refresh_backoff_until.erase(job.host);
                }
                else
                {
                    auto& failures = refresh_failures[job.host];
                    ++failures;
                    const auto index = (std::min)(static_cast<size_t>(failures - 1), std::size(target_refresh_backoff) - 1);
                    refresh_backoff_until[job.host] = steady_clock::now() + target_refresh_backoff[index];
                }
                active_refreshes.erase(job.host);
                active_refresh_ids.erase(job.host);
            }
            try { job.promise->set_value(result); } catch (...) {}
        }
    }
    struct TargetRefreshWorkerShutdown
    {
        ~TargetRefreshWorkerShutdown()
        {
            { std::lock_guard<std::mutex> lock(refresh_mutex); refresh_worker_stopping = true; }
            refresh_cv.notify_all();
            if (refresh_worker.joinable()) refresh_worker.join();
        }
    } target_refresh_worker_shutdown;
    std::shared_future<RefreshResult> schedule_target_refresh(std::string const& host, std::string const& config, bool force, Windows::Data::Json::JsonArray const& logs, bool background = false)
    {
        std::lock_guard<std::mutex> lock(refresh_mutex);
        auto active = active_refreshes.find(host);
        if (active != active_refreshes.end())
        {
            const auto id = active_refresh_ids.count(host) ? active_refresh_ids[host] : 0;
            stage(logs, "TARGET_IP_REFRESH_JOINED host=" + host + " task_id=" + std::to_string(id));
            return active->second;
        }
        const auto backoff = refresh_backoff_until.find(host);
        if (!force && backoff != refresh_backoff_until.end() && backoff->second > steady_clock::now())
        {
            stage(logs, "TARGET_IP_REFRESH_BACKOFF host=" + host + " remaining_ms=" + std::to_string(duration_cast<milliseconds>(backoff->second - steady_clock::now()).count()));
            return {};
        }
        const auto refresh_id = next_refresh_id.fetch_add(1);
        auto promise = std::make_shared<std::promise<RefreshResult>>();
        auto future = promise->get_future().share();
        active_refreshes.emplace(host, future);
        active_refresh_ids[host] = refresh_id;
        refresh_queue.push(RefreshJob{ host, config, promise, refresh_id, background });
        if (!refresh_worker_started)
        {
            refresh_worker_stopping = false;
            try { refresh_worker = std::thread(target_refresh_worker_loop); refresh_worker_started = true; }
            catch (std::exception const& e)
            {
                active_refreshes.erase(host);
                active_refresh_ids.erase(host);
                RefreshResult failed;
                failed.error = std::string("worker creation failed: ") + e.what();
                failed.refresh_id = refresh_id;
                failed.diagnostics.push_back("TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=WORKER_START result=failed error=" + escape_diagnostic(failed.error));
                try { promise->set_value(std::move(failed)); } catch (...) {}
                stage(logs, "TARGET_IP_REFRESH_TASK id=" + std::to_string(refresh_id) + " host=" + host + " phase=WORKER_START result=failed error=" + escape_diagnostic(std::string(e.what())));
                return future;
            }
        }
        stage(logs, "TARGET_IP_REFRESH_SCHEDULED host=" + host + " task_id=" + std::to_string(refresh_id) + (background ? " mode=background" : " mode=foreground"));
        refresh_cv.notify_one();
        return future;
    }
    bool wait_target_refresh(std::shared_future<RefreshResult> const& future, HANDLE cancel_event, Windows::Data::Json::JsonArray const& logs, RefreshResult& result)
    {
        if (!future.valid()) return false;
        const auto deadline = steady_clock::now() + target_refresh_wait;
        while (steady_clock::now() < deadline)
        {
            if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { stage(logs, "TARGET_IP_REFRESH_WAIT=CANCELED"); return false; }
            if (future.wait_for(milliseconds(100)) == std::future_status::ready) { result = future.get(); return result.success; }
        }
        stage(logs, "TARGET_IP_REFRESH_WAIT=TIMEOUT");
        return false;
    }
    std::vector<std::string> resolve_target_ips(std::string const& host, std::string const& config, HANDLE cancel_event, Windows::Data::Json::JsonArray const& logs, TargetCacheLookup& lookup, bool force_refresh = false)
    {
        lookup = lookup_target_cache(host, logs);
        if (lookup.state == TargetCacheState::Fresh) return lookup.ips;
        if (force_refresh) stage(logs, "TARGET_IP_REFRESH_FORCE=true reason=ECH_CONFIG_REFRESH_RETRY");
        auto future = schedule_target_refresh(lower_ascii(host), config, force_refresh, logs, lookup.state == TargetCacheState::Stale && !force_refresh);
        if (lookup.state == TargetCacheState::Stale && !force_refresh)
        {
            (void)future;
            stage(logs, "TARGET_IP_REFRESH=background; stale addresses remain eligible");
            return lookup.ips;
        }
        RefreshResult result;
        const bool refresh_succeeded = wait_target_refresh(future, cancel_event, logs, result);
        append_refresh_diagnostics(logs, result);
        if (refresh_succeeded) return result.ips;
        lookup.ech_config_rejected = result.ech_config_rejected;
        lookup.ech_config_rejection_reason = result.ech_config_rejection_reason;
        if (future.valid()) stage(logs, "TARGET_IP_REFRESH=failed reason=" + result.error);
        else stage(logs, "TARGET_IP_REFRESH=unavailable; no valid cache fallback");
        return {};
    }
    std::string request_json(std::string const& url, std::string const& method, std::string const& header_json, std::string const& request_body, bool enable_ech, uint32_t timeout_ms, HANDLE cancel_event, std::shared_ptr<std::atomic<SOCKET>> active_socket, std::string const& retry_excluded_ip)
    {
        Windows::Data::Json::JsonArray logs;
        const auto started = steady_clock::now();
        const auto ech_rejection_refresh_generation_at_request = ech_rejection_refresh_generation.load();
        std::string failure_phase = "REQUEST_SETUP";
        std::string target_ip;
        try
        {
            failure_phase = "URL_PARSE";
            log_url_bytes(logs, "URL_PRE_PARSE", url);
            auto normalized_url = normalize_url(url);
            if (normalized_url != url) log_url_bytes(logs, "URL_NORMALIZED", normalized_url);
            UrlParts parts;
            try { parts = parse_url(normalized_url); }
            catch (hresult_error const& e) { stage(logs, "URL_PARSE=FAILED " + utf8(e.message())); throw; }
            stage(logs, "URL_PARSE=OK host=" + parts.host + " path=" + escape_diagnostic(parts.path));
            if (method.empty() || !std::all_of(method.begin(), method.end(), [](unsigned char c) { return std::isalnum(c) || std::string("!#$%&'*+-.^_`|~").find(static_cast<char>(c)) != std::string::npos; })) throw hresult_invalid_argument(L"HTTP 方法无效");
            timeout_ms = (std::max)(timeout_ms, 1000u);
            if (!enable_ech) throw hresult_invalid_argument(L"This component requires ECH; use the system transport for ordinary TLS");
            stage(logs, "MODE=ECH_DIRECT");
            failure_phase = "SOCKET_STARTUP";
            WSADATA wsa{}; const int wsa_result = WSAStartup(MAKEWORD(2, 2), &wsa); if (wsa_result != 0) { stage(logs, "WSA_STARTUP_FAILED rc=" + std::to_string(wsa_result)); throw hresult_error(HRESULT_FROM_WIN32(wsa_result), L"WSAStartup failed"); }
            SSL_CTX* ctx = nullptr;
            SSL* ssl = nullptr;
            SOCKET sock = INVALID_SOCKET;
            std::shared_ptr<PooledEchConnection> pooled_connection;
            auto request_deadline = steady_clock::time_point::max();
            const auto pool_key = connection_pool_key(parts.host, parts.port);
            if (retry_excluded_ip.empty()) pooled_connection = take_pooled_connection(pool_key, logs);
            else stage(logs, "ECH_CONNECTION_POOL=BYPASS alternate_ip_retry=true");
            if (pooled_connection)
            {
                sock = std::exchange(pooled_connection->socket, INVALID_SOCKET);
                ssl = std::exchange(pooled_connection->ssl, nullptr);
                ctx = std::exchange(pooled_connection->context, nullptr);
                target_ip = pooled_connection->ip;
                failure_phase = "ECH_CONNECTION_POOL_REUSE";
                request_deadline = steady_clock::now() + milliseconds(timeout_ms);
                stage(logs, "MODE=ECH_DIRECT; connection reused with prior strict ECH and certificate validation");
            }
            else
            {
            failure_phase = "TLS_CONTEXT_INIT";
            ctx = make_context(logs); if (!ctx) { WSACleanup(); throw hresult_error(E_FAIL, L"OpenSSL trust store unavailable"); }
            std::string ech_config;
            std::vector<std::string> target_ips;
            std::vector<std::string> bootstrap_ips;
            TargetCacheLookup target_cache_lookup;
            bool ech_config_refresh_retry_used = false;
            std::string ech_config_rejection_reason;
            uint64_t ech_config_generation_at_request = 0;
            auto force_refresh_ech_config = [&](std::string const& trigger_reason) -> bool
            {
                if (ech_config_refresh_retry_used)
                {
                    stage(logs, "ECH_CONFIG_REFRESH_RETRY=SKIPPED reason=already_used trigger_reason=" + (trigger_reason.empty() ? std::string("unknown") : trigger_reason));
                    return false;
                }
                ech_config_refresh_retry_used = true;
                std::unique_lock<std::mutex> refresh_lock(ech_rejection_refresh_mutex);
                std::string latest_config;
                uint64_t latest_generation = 0;
                {
                    std::lock_guard<std::mutex> cache_lock(cache_mutex);
                    latest_config = cached_ech_config;
                    latest_generation = ech_config_generation;
                }
                const auto previous_config = ech_config;
                const auto reason = trigger_reason.empty() ? std::string("confirmed_ech_rejection") : trigger_reason;
                stage(logs, "ECH_CONFIG_REFRESH_TRIGGER reason=" + reason + " host=" + parts.host);
                if (ech_rejection_refresh_generation.load() > ech_rejection_refresh_generation_at_request)
                {
                    if (latest_generation > ech_config_generation_at_request && !latest_config.empty())
                    {
                        ech_config = std::move(latest_config);
                        stage(logs, "ECH_CONFIG_REFRESH_FETCH result=success bytes=" + std::to_string(ech_config.size()) + " same_as_previous=" + (ech_config == previous_config ? "true" : "false") + " joined_concurrent_refresh=true");
                        stage(logs, "ECH_CONFIG_REFRESH_RETRY=READY source=concurrent_refresh");
                        return true;
                    }
                    stage(logs, "ECH_CONFIG_REFRESH_FETCH result=failed same_as_previous=true joined_concurrent_refresh=true");
                    stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT result=failed stage=concurrent_refresh");
                    return false;
                }
                if (latest_generation > ech_config_generation_at_request && !latest_config.empty())
                {
                    ech_config = std::move(latest_config);
                    stage(logs, "ECH_CONFIG_REFRESH_FETCH result=success bytes=" + std::to_string(ech_config.size()) + " same_as_previous=" + (ech_config == previous_config ? "true" : "false") + " joined_concurrent_refresh=true");
                    stage(logs, "ECH_CONFIG_REFRESH_RETRY=READY source=concurrent_refresh");
                    return true;
                }
                ech_rejection_refresh_generation.fetch_add(1);
                stage(logs, "ECH_CONFIG_REFRESH_RETRY=START trigger_reason=" + reason);
                invalidate_ech_cache(logs);
                failure_phase = "ECH_CONFIG_REFRESH_RETRY";
                ech_config = bootstrap_ech_config(ctx, bootstrap_ips, logs);
                const bool fetched = !ech_config.empty();
                stage(logs, "ECH_CONFIG_REFRESH_FETCH result=" + std::string(fetched ? "success" : "failed") + " bytes=" + std::to_string(ech_config.size()) + " same_as_previous=" + (ech_config == previous_config ? "true" : "false"));
                if (!fetched) stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT result=failed stage=CONFIG_FETCH");
                return fetched;
            };
            {
                failure_phase = "ECH_CONFIG_FETCH";
                stage(logs, "ECH_CONFIG_FETCH=START");
                uint64_t generation_before_fetch = 0;
                { std::lock_guard<std::mutex> cache_lock(cache_mutex); generation_before_fetch = ech_config_generation; }
                ech_config = bootstrap_ech_config(ctx, bootstrap_ips, logs);
                {
                    std::lock_guard<std::mutex> cache_lock(cache_mutex);
                    if (ech_config_generation > generation_before_fetch && !cached_ech_config.empty()) ech_config = cached_ech_config;
                    ech_config_generation_at_request = ech_config_generation;
                }
                if (ech_config.empty()) { SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"ECH retry config unavailable"); }
                stage(logs, "ECH_CONFIG_FETCH=OK bytes=" + std::to_string(ech_config.size()));
                failure_phase = "TARGET_IP_RESOLUTION";
                target_ips = resolve_target_ips(parts.host, ech_config, cancel_event, logs, target_cache_lookup);
                if (target_ips.empty() && target_cache_lookup.ech_config_rejected)
                {
                    ech_config_rejection_reason = target_cache_lookup.ech_config_rejection_reason;
                    if (force_refresh_ech_config(ech_config_rejection_reason))
                    {
                        target_cache_lookup = {};
                        target_ips = resolve_target_ips(parts.host, ech_config, cancel_event, logs, target_cache_lookup, true);
                        stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT source=DOH result=" + std::string(target_ips.empty() ? "failed" : "success"));
                    }
                    else stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT source=DOH result=failed reason=config_refresh_unavailable_or_already_used");
                    if (target_ips.empty() && target_cache_lookup.ech_config_rejected) invalidate_ech_cache(logs);
                }
                if (target_ips.empty()) { SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"DoH over ECH could not resolve target"); }
            }
            request_deadline = steady_clock::now() + milliseconds(timeout_ms);
            stage(logs, "TARGET_IP_CANDIDATES=" + format_ip_list(target_ips) + "; count=" + std::to_string(target_ips.size()) + "; staggered TCP race with strict serial ECH/TLS fallback");
            bool ech_config_rejected = false;
            for (unsigned config_round = 0; config_round < 2 && !ssl; ++config_round)
            {
                if (config_round != 0)
                {
                    if (!ech_config_rejected) break;
                    if (!force_refresh_ech_config(ech_config_rejection_reason)) break;
                    target_cache_lookup = {};
                    target_ips = resolve_target_ips(parts.host, ech_config, cancel_event, logs, target_cache_lookup, true);
                    if (target_ips.empty()) { ech_config_rejected = target_cache_lookup.ech_config_rejected; ech_config_rejection_reason = target_cache_lookup.ech_config_rejection_reason; stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT source=TARGET_HANDSHAKE result=failed stage=DOH_RESOLUTION"); break; }
                    ech_config_rejected = false;
                    stage(logs, "ECH_CONFIG_REFRESH_RETRY=READY source=TARGET_HANDSHAKE");
                }
                for (unsigned target_round = 0; target_round < 2 && !ssl; ++target_round)
                {
                std::unordered_set<std::string> excluded_target_ips;
                if (!retry_excluded_ip.empty()) excluded_target_ips.insert(retry_excluded_ip);
                while (true)
                {
                    failure_phase = "TARGET_TCP_CONNECT";
                    if (steady_clock::now() >= request_deadline) { SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP request timed out"); }
                    auto race = connect_race(target_ips, excluded_target_ips, parts.port, "TARGET_ECH", parts.host, logs, cancel_event, timeout_ms);
                    if (race.socket == INVALID_SOCKET)
                    {
                        if (race.canceled && cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                        break;
                    }
                    const auto address = race.ip;
                    excluded_target_ips.insert(address);
                    auto attempt_started = steady_clock::now();
                    stage(logs, "TARGET_CONNECT_ATTEMPT address=" + address + " TCP_elapsed_ms=" + std::to_string(race.elapsed_ms));
                    sock = race.socket;
                    if (steady_clock::now() >= request_deadline) { closesocket(sock); sock = INVALID_SOCKET; SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP request timed out"); }
                    active_socket->store(sock);
                    std::string handshake_failure;
                    failure_phase = "TARGET_TLS_ECH_HANDSHAKE";
                    ssl = handshake(ctx, sock, parts.host, ech_config, enable_ech, logs, &handshake_failure, "FINAL_TARGET");
                    if (!ssl)
                    {
                        if (is_ech_config_rejection(handshake_failure))
                        {
                            ech_config_rejected = true;
                            ech_config_rejection_reason = handshake_failure;
                            stage(logs, "ECH_CONFIG_REFRESH_TRIGGER source=TARGET_HANDSHAKE reason=" + handshake_failure + " host=" + parts.host);
                        }
                        stage(logs, "TARGET_CONNECT_ATTEMPT_FAILED address=" + address + " phase=" + handshake_failure + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - attempt_started).count()));
                        record_ip_tcp_result("TARGET_ECH", parts.host, parts.port, address, true, race.elapsed_ms, false);
                        closesocket(sock); sock = INVALID_SOCKET; active_socket->store(INVALID_SOCKET);
                        if (steady_clock::now() >= request_deadline) { SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"TLS/ECH handshake timed out"); }
                        continue;
                    }
                    record_ip_tcp_result("TARGET_ECH", parts.host, parts.port, address, true, race.elapsed_ms, true);
                    target_ip = address;
                    if (config_round != 0) stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT source=TARGET_HANDSHAKE result=success");
                    stage(logs, "TARGET_CONNECT_ATTEMPT_OK address=" + address + " elapsed_ms=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - attempt_started).count()));
                    break;
                }
                if (ssl || target_round != 0 || target_cache_lookup.state != TargetCacheState::Stale) break;
                failure_phase = "TARGET_IP_REFRESH";
                stage(logs, "STALE_TARGET_IPS_FAILED; waiting once for refreshed DoH addresses");
                auto refresh = schedule_target_refresh(lower_ascii(parts.host), ech_config, true, logs);
                RefreshResult refreshed;
                const bool refresh_succeeded = wait_target_refresh(refresh, cancel_event, logs, refreshed);
                append_refresh_diagnostics(logs, refreshed);
                if (refresh_succeeded && !refreshed.ips.empty())
                {
                    target_ips = std::move(refreshed.ips);
                    stage(logs, "STALE_TARGET_RETRY=using refreshed addresses " + format_ip_list(target_ips));
                }
                else { stage(logs, "STALE_TARGET_RETRY=refresh unavailable or failed"); break; }
                }
            }
            if (ech_config_refresh_retry_used)
                stage(logs, "ECH_CONFIG_REFRESH_RETRY_RESULT result=" + std::string(ssl ? "success" : "failed") + " stage=TARGET_CONNECTION retry_count=1");
            if (!ssl)
            {
                if (ech_config_rejected) invalidate_ech_cache(logs);
                SSL_CTX_free(ctx); WSACleanup();
                throw hresult_error(E_FAIL, enable_ech ? L"All target IP attempts failed TLS/ECH verification" : L"All target IP attempts failed");
            }
            stage(logs, "FINAL_TARGET_IP=" + target_ip);
            }
            failure_phase = "HTTP_REQUEST_BUILD";
            Windows::Data::Json::JsonObject request_headers;
            if (!header_json.empty())
            {
                try { request_headers = Windows::Data::Json::JsonObject::Parse(to_hstring(header_json)); }
                catch (hresult_error const&) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw; }
            }
            std::unordered_set<std::string> restricted{ "host", "content-length", "transfer-encoding", "connection", "accept-encoding" };
            std::string req = method + " " + parts.path + " HTTP/1.1\r\nHost: " + parts.host + (parts.port == "443" ? "" : ":" + parts.port) + "\r\nConnection: keep-alive\r\nAccept-Encoding: identity\r\n";
            bool has_content_type = false;
            bool has_cookie = false;
            for (auto const& entry : request_headers)
            {
                auto name = utf8(entry.Key()); auto value = utf8(entry.Value().GetString()); auto lowered = lower_ascii(name);
                if (name.empty() || name.find_first_of("\r\n:") != std::string::npos || value.find_first_of("\r\n") != std::string::npos) throw hresult_invalid_argument(L"请求头格式无效");
                if (restricted.count(lowered)) throw hresult_invalid_argument(L"Host、Content-Length、Transfer-Encoding、Connection 和 Accept-Encoding 由传输层管理");
                if (lowered == "content-type") has_content_type = true;
                if (lowered == "cookie") has_cookie = true;
                req += name + ": " + value + "\r\n";
            }
            if (!has_cookie) req += "Cookie: " + std::string("chii_searchDateLine=") + std::to_string(duration_cast<seconds>(system_clock::now().time_since_epoch()).count()) + "\r\n";
            if (!request_body.empty())
            {
                if (!has_content_type) req += "Content-Type: application/octet-stream\r\n";
                req += "Content-Length: " + std::to_string(request_body.size()) + "\r\n";
            }
            req += "\r\n";
            auto http_started = steady_clock::now();
            active_socket->store(sock);
            failure_phase = "HTTP_REQUEST_WRITE";
            if (!write_all(ssl, req, cancel_event) || (!request_body.empty() && !write_all(ssl, request_body, cancel_event))) { SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) throw hresult_canceled(); throw hresult_error(E_FAIL, L"HTTP request write failed"); }

            constexpr size_t max_header_bytes = 128 * 1024;
            std::string raw, header_block, body;
            char buffer[16384];
            const auto response_headers_started = steady_clock::now();
            auto log_response_headers_elapsed = [&]()
            {
                stage(logs, "HTTP_RESPONSE_HEADERS_ELAPSED_MS=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - response_headers_started).count()));
            };
            failure_phase = "HTTP_RESPONSE_HEADERS";
            while (raw.find("\r\n\r\n") == std::string::npos)
            {
                if (steady_clock::now() >= request_deadline) { log_response_headers_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP response headers timed out"); }
                if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_headers_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                int n = SSL_read(ssl, buffer, sizeof(buffer));
                if (n <= 0)
                {
                    const int ssl_error = SSL_get_error(ssl, n);
                    const int winsock_error = WSAGetLastError();
                    if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_headers_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                    if (ssl_error == SSL_ERROR_ZERO_RETURN || (ssl_error == SSL_ERROR_SYSCALL && n == 0)) break;
                    log_response_headers_elapsed();
                    log_tls_failure(ssl, n, logs, "HTTP_HEADERS_READ_FAILED");
                    const HRESULT read_error = ssl_error == SSL_ERROR_SYSCALL && winsock_error != 0 ? HRESULT_FROM_WIN32(winsock_error) : E_FAIL;
                    SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup();
                    throw hresult_error(read_error, L"HTTP response headers read failed");
                }
                raw.append(buffer, n);
                if (raw.size() > max_header_bytes) { log_response_headers_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP headers exceed size limit"); }
            }
            log_response_headers_elapsed();
            auto sep = raw.find("\r\n\r\n");
            if (sep == std::string::npos) { SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response ended before headers completed"); }
            header_block = raw.substr(0, sep); body = raw.substr(sep + 4);
            auto status_end = header_block.find("\r\n");
            auto status_line = header_block.substr(0, status_end);
            const bool http11_response = status_line.rfind("HTTP/1.1 ", 0) == 0;
            std::smatch status_match;
            if (!std::regex_match(status_line, status_match, std::regex("HTTP/1\\.[01] ([0-9]{3})(?: .*)?"))) { SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP status line is invalid"); }
            const int status_code = std::stoi(status_match[1].str());
            if (status_code >= 100 && status_code < 200) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_NOTIMPL, L"Interim HTTP responses are not supported"); }
            if (status_code >= 100 && status_code < 200) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_NOTIMPL, L"Interim HTTP responses are not supported"); }
            Windows::Data::Json::JsonObject response_headers;
            std::optional<uint64_t> content_length;
            bool chunked = false;
            bool connection_close = false;
            bool connection_keep_alive = false;
            auto line_start = status_end == std::string::npos ? header_block.size() : status_end + 2;
            while (line_start < header_block.size())
            {
                auto line_end = header_block.find("\r\n", line_start); if (line_end == std::string::npos) line_end = header_block.size();
                auto line = header_block.substr(line_start, line_end - line_start); auto colon = line.find(':');
                if (colon == std::string::npos || colon == 0) { SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response header is malformed"); }
                auto name = line.substr(0, colon); auto value_start = colon + 1; while (value_start < line.size() && (line[value_start] == ' ' || line[value_start] == '\t')) ++value_start;
                if (!std::all_of(name.begin(), name.end(), [](unsigned char c) { return std::isalnum(c) || std::string("!#$%&'*+-.^_`|~").find(static_cast<char>(c)) != std::string::npos; })) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response header name is invalid"); }
                auto value = line.substr(value_start); auto lowered = lower_ascii(name);
                if (lowered == "content-length") { try { size_t consumed = 0; auto parsed = std::stoull(value, &consumed); if (consumed != value.size() || (content_length && *content_length != parsed)) throw std::invalid_argument("length"); content_length = parsed; } catch (...) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP Content-Length is invalid"); } }
                if (lowered == "transfer-encoding")
                {
                    auto transfer = lower_ascii(value);
                    if (transfer.find("chunked") == std::string::npos || transfer.find(',') != std::string::npos) { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_NOTIMPL, L"Unsupported HTTP Transfer-Encoding"); }
                    chunked = true;
                }
                if (lowered == "connection")
                {
                    const auto connection_value = lower_ascii(value);
                    if (connection_value.find("close") != std::string::npos) connection_close = true;
                    if (connection_value.find("keep-alive") != std::string::npos) connection_keep_alive = true;
                }
                if (lowered == "content-encoding" && lower_ascii(value) != "identity") { SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_NOTIMPL, L"Compressed HTTP responses are not supported"); }
                std::string existing; if (response_headers.HasKey(to_hstring(name))) { existing = utf8(response_headers.GetNamedString(to_hstring(name))); response_headers.SetNamedValue(to_hstring(name), Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(existing + ", " + value))); } else response_headers.Insert(to_hstring(name), Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(value)));
                line_start = line_end + 2;
            }
            failure_phase = "HTTP_RESPONSE_BODY";
            const auto response_body_started = steady_clock::now();
            bool response_body_elapsed_logged = false;
            auto log_response_body_elapsed = [&]()
            {
                if (!response_body_elapsed_logged)
                {
                    stage(logs, "HTTP_RESPONSE_BODY_ELAPSED_MS=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - response_body_started).count()));
                    response_body_elapsed_logged = true;
                }
            };
            if (content_length && *content_length > max_http_body_bytes) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit"); }
            auto need_body = method != "HEAD" && status_code != 204 && status_code != 304 && (status_code < 100 || status_code >= 200);
            if (need_body && !content_length && !chunked && !connection_close) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response has no valid body termination rule"); }
            if (status_code >= 300 && status_code < 400 && response_headers.HasKey(L"Location")) stage(logs, "HTTP_REDIRECT_NOT_FOLLOWED location=" + utf8(response_headers.GetNamedString(L"Location")));
            if (chunked && content_length) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response must not combine Transfer-Encoding and Content-Length"); }
            auto expected_wire = (need_body && content_length && !chunked) ? *content_length : std::numeric_limits<uint64_t>::max();
            if (body.size() > max_http_body_bytes) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit"); }
            ChunkedResponseState chunked_state;
            while (need_body && chunked)
            {
                bool chunked_complete = false;
                try { chunked_complete = chunked_state.Update(body); }
                catch (...) { log_response_body_elapsed(); SSL_free(ssl); ssl = nullptr; closesocket(sock); sock = INVALID_SOCKET; active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); ctx = nullptr; pooled_connection.reset(); WSACleanup(); throw; }
                if (chunked_complete) break;
                if (steady_clock::now() >= request_deadline) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP response body timed out"); }
                if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                int n = SSL_read(ssl, buffer, sizeof(buffer));
                if (n <= 0)
                {
                    const int ssl_error = SSL_get_error(ssl, n);
                    const int winsock_error = WSAGetLastError();
                    if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                    if (ssl_error == SSL_ERROR_ZERO_RETURN || (ssl_error == SSL_ERROR_SYSCALL && n == 0)) break;
                    log_response_body_elapsed();
                    log_tls_failure(ssl, n, logs, "HTTP_BODY_READ_FAILED");
                    const HRESULT read_error = ssl_error == SSL_ERROR_SYSCALL && winsock_error != 0 ? HRESULT_FROM_WIN32(winsock_error) : E_FAIL;
                    SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup();
                    throw hresult_error(read_error, L"HTTP response body read failed");
                }
                body.append(buffer, n); if (body.size() > max_http_body_bytes) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit"); }
            }
            if (need_body && chunked && !chunked_state.complete) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP chunked response ended before its terminal chunk"); }
            if (need_body && chunked && chunked_state.offset != body.size()) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"Unexpected data after terminal HTTP chunk"); }

            while (need_body && !chunked && content_length && body.size() < expected_wire)
            {
                if (steady_clock::now() >= request_deadline) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP response body timed out"); }
                if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                int n = SSL_read(ssl, buffer, sizeof(buffer));
                if (n <= 0)
                {
                    const int ssl_error = SSL_get_error(ssl, n);
                    const int winsock_error = WSAGetLastError();
                    if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                    if (ssl_error == SSL_ERROR_ZERO_RETURN || (ssl_error == SSL_ERROR_SYSCALL && n == 0)) break;
                    log_response_body_elapsed();
                    log_tls_failure(ssl, n, logs, "HTTP_BODY_READ_FAILED");
                    const HRESULT read_error = ssl_error == SSL_ERROR_SYSCALL && winsock_error != 0 ? HRESULT_FROM_WIN32(winsock_error) : E_FAIL;
                    SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup();
                    throw hresult_error(read_error, L"HTTP response body read failed");
                }
                body.append(buffer, n);
                if (body.size() > max_http_body_bytes) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit"); }
            }
            if (need_body && content_length && !chunked && body.size() != *content_length) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); active_socket->store(INVALID_SOCKET); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response ended before Content-Length bytes arrived"); }
            if (need_body && !content_length && !chunked)
            {
                while (true)
                {
                    if (steady_clock::now() >= request_deadline) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(HRESULT_FROM_WIN32(WSAETIMEDOUT), L"HTTP response body timed out"); }
                    if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); }
                    int n = SSL_read(ssl, buffer, sizeof(buffer));
                    if (n <= 0) { const int ssl_error = SSL_get_error(ssl, n); const int winsock_error = WSAGetLastError(); if (cancel_event && WaitForSingleObject(cancel_event, 0) == WAIT_OBJECT_0) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_canceled(); } if (ssl_error == SSL_ERROR_ZERO_RETURN || (ssl_error == SSL_ERROR_SYSCALL && n == 0)) break; log_response_body_elapsed(); log_tls_failure(ssl, n, logs, "HTTP_BODY_READ_FAILED"); const HRESULT read_error = ssl_error == SSL_ERROR_SYSCALL && winsock_error != 0 ? HRESULT_FROM_WIN32(winsock_error) : E_FAIL; SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(read_error, L"HTTP response body read failed"); }
                    body.append(buffer, n); if (body.size() > max_http_body_bytes) { log_response_body_elapsed(); SSL_free(ssl); closesocket(sock); SSL_CTX_free(ctx); WSACleanup(); throw hresult_error(E_FAIL, L"HTTP response body exceeds size limit"); }
                }
            }
            const bool unexpected_no_body_data = !need_body && !body.empty();
            const auto response_wire_body_bytes = need_body ? body.size() : size_t(0);
            if (!need_body) body.clear();
            if (chunked && need_body) body = std::move(chunked_state.decoded);
            log_response_body_elapsed();
            const char* response_framing = !need_body ? "no-body" : chunked ? "chunked-terminal" : content_length ? "content-length" : "connection-close";
            stage(logs, "HTTP_RESPONSE_SUMMARY status=" + std::to_string(status_code) +
                " framing=" + response_framing +
                " content_length=" + (content_length ? std::to_string(*content_length) : std::string("none")) +
                " wire_body_bytes=" + std::to_string(response_wire_body_bytes) +
                " body_bytes=" + std::to_string(body.size()));
            const bool self_delimited_response = !need_body || content_length.has_value() || chunked;
            fd_set pending_read; FD_ZERO(&pending_read); FD_SET(sock, &pending_read);
            timeval no_wait{};
            const int pending_socket_data = select(0, &pending_read, nullptr, nullptr, &no_wait);
            const bool poolable = !connection_close && (http11_response || connection_keep_alive) && self_delimited_response && !unexpected_no_body_data && SSL_pending(ssl) == 0 && pending_socket_data == 0;
            active_socket->store(INVALID_SOCKET);
            if (poolable)
            {
                if (!pooled_connection)
                {
                    WSADATA pooled_wsa{};
                    if (WSAStartup(MAKEWORD(2, 2), &pooled_wsa) == 0)
                    {
                        pooled_connection = std::make_shared<PooledEchConnection>();
                        pooled_connection->owns_winsock_reference = true;
                    }
                }
                if (pooled_connection)
                {
                    pooled_connection->socket = sock; sock = INVALID_SOCKET;
                    pooled_connection->ssl = ssl; ssl = nullptr;
                    pooled_connection->context = ctx; ctx = nullptr;
                    pooled_connection->ip = target_ip;
                    if (!store_pooled_connection(pool_key, pooled_connection, logs)) pooled_connection.reset();
                }
            }
            if (ssl) SSL_free(ssl);
            if (sock != INVALID_SOCKET) closesocket(sock);
            if (ctx) SSL_CTX_free(ctx);
            pooled_connection.reset();
            WSACleanup();
            stage(logs, "HTTP_READ_ELAPSED_MS=" + std::to_string(duration_cast<milliseconds>(steady_clock::now() - http_started).count()));
            auto elapsed = duration_cast<milliseconds>(steady_clock::now() - started).count();
            stage(logs, "TOTAL_MS=" + std::to_string(elapsed));
            auto json = Windows::Data::Json::JsonObject{}; json.Insert(L"ok", Windows::Data::Json::JsonValue::CreateBooleanValue(true)); json.Insert(L"statusCode", Windows::Data::Json::JsonValue::CreateNumberValue(status_code)); json.Insert(L"headers", response_headers); json.Insert(L"bodyBase64", Windows::Data::Json::JsonValue::CreateStringValue(Windows::Security::Cryptography::CryptographicBuffer::EncodeToBase64String(Windows::Security::Cryptography::CryptographicBuffer::CreateFromByteArray(std::vector<uint8_t>(body.begin(), body.end()))))); json.Insert(L"bodyBytes", Windows::Data::Json::JsonValue::CreateNumberValue(body.size())); json.Insert(L"redirectPolicy", Windows::Data::Json::JsonValue::CreateStringValue(L"not-followed")); json.Insert(L"compressionPolicy", Windows::Data::Json::JsonValue::CreateStringValue(L"identity-only")); json.Insert(L"ip", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(target_ip)));
            return to_string(json.Stringify());
        }
        catch (hresult_error const& e)
        {
            active_socket->store(INVALID_SOCKET);
            const auto elapsed_ms = duration_cast<milliseconds>(steady_clock::now() - started).count();
            const auto hresult_code = static_cast<uint32_t>(e.code());
            const auto win32_error = (hresult_code & 0xFFFF0000u) == 0x80070000u ? hresult_code & 0xFFFFu : 0u;
            const bool canceled = hresult_code == static_cast<uint32_t>(HRESULT_FROM_WIN32(ERROR_CANCELLED)) || hresult_code == static_cast<uint32_t>(E_ABORT);
            std::ostringstream hresult_text;
            hresult_text << "0x" << std::uppercase << std::hex << hresult_code;
            const auto error_message = utf8(e.message());
            stage(logs, "NATIVE_FAILURE phase=" + failure_phase + " hresult=" + hresult_text.str() +
                " win32Error=" + std::to_string(win32_error) + " canceled=" + (canceled ? "true" : "false") +
                " elapsed_ms=" + std::to_string(elapsed_ms) + " message=" + error_message);
            auto json = Windows::Data::Json::JsonObject{};
            json.Insert(L"ok", Windows::Data::Json::JsonValue::CreateBooleanValue(false));
            json.Insert(L"logs", logs);
            json.Insert(L"error", Windows::Data::Json::JsonValue::CreateStringValue(e.message()));
            json.Insert(L"phase", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(failure_phase)));
            json.Insert(L"hresult", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(hresult_code)));
            json.Insert(L"win32Error", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(win32_error)));
            json.Insert(L"canceled", Windows::Data::Json::JsonValue::CreateBooleanValue(canceled));
            json.Insert(L"elapsedMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(elapsed_ms)));
            json.Insert(L"failedIp", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(target_ip)));
            return to_string(json.Stringify());
        }
        catch (std::exception const& e)
        {
            active_socket->store(INVALID_SOCKET);
            const auto elapsed_ms = duration_cast<milliseconds>(steady_clock::now() - started).count();
            stage(logs, std::string("NATIVE_FAILURE phase=") + failure_phase + " hresult=0x80004005 win32Error=0 canceled=false elapsed_ms=" + std::to_string(elapsed_ms) + " message=" + e.what());
            auto json = Windows::Data::Json::JsonObject{};
            json.Insert(L"ok", Windows::Data::Json::JsonValue::CreateBooleanValue(false));
            json.Insert(L"logs", logs);
            json.Insert(L"error", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(e.what())));
            json.Insert(L"phase", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(failure_phase)));
            json.Insert(L"hresult", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(static_cast<uint32_t>(E_FAIL))));
            json.Insert(L"win32Error", Windows::Data::Json::JsonValue::CreateNumberValue(0));
            json.Insert(L"canceled", Windows::Data::Json::JsonValue::CreateBooleanValue(false));
            json.Insert(L"elapsedMs", Windows::Data::Json::JsonValue::CreateNumberValue(static_cast<double>(elapsed_ms)));
            json.Insert(L"failedIp", Windows::Data::Json::JsonValue::CreateStringValue(to_hstring(target_ip)));
            return to_string(json.Stringify());
        }
    }

    IAsyncOperation<hstring> request_async(std::string url, std::string method, std::string headers_json, std::string body, bool enable_ech, uint32_t timeout_ms, std::string retry_excluded_ip, std::shared_ptr<std::atomic<bool>> canceled)
    {
        auto cancellation = co_await winrt::get_cancellation_token();
        cancellation.callback([canceled]() { canceled->store(true); });
        co_await resume_background();
        std::shared_lock<std::shared_mutex> request_lock(request_lifecycle_mutex);
        if (canceled->load()) throw hresult_canceled();
        auto cancel_event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        auto worker_cancel = canceled;
        auto active_socket = std::make_shared<std::atomic<SOCKET>>(INVALID_SOCKET);
        auto watcher_done = std::make_shared<std::atomic<bool>>(false);
        std::thread watcher([worker_cancel, active_socket, cancel_event, watcher_done]()
        {
            while (!worker_cancel->load() && !watcher_done->load()) Sleep(10);
            if (worker_cancel->load())
            {
                SetEvent(cancel_event);
                auto socket = active_socket->load();
                if (socket != INVALID_SOCKET) shutdown(socket, SD_BOTH);
            }
        });
        try
        {
                auto result = request_json(url, method, headers_json, body, enable_ech, timeout_ms, cancel_event, active_socket, retry_excluded_ip);
            watcher_done->store(true); watcher.join(); CloseHandle(cancel_event); co_return to_hstring(result);
        }
        catch (...)
        {
            auto error = std::current_exception();
            watcher_done->store(true); watcher.join(); CloseHandle(cancel_event);
            if (canceled->load()) throw hresult_canceled();
            std::rethrow_exception(error);
        }
    }
}

namespace winrt::Bangumi::Network::Native::implementation
{
    IAsyncAction EchHttpClient::ClearCacheAsync()
    {
        co_await resume_background();
        std::unique_lock<std::shared_mutex> request_lock(request_lifecycle_mutex);

        std::vector<std::shared_future<RefreshResult>> pending;
        {
            std::lock_guard<std::mutex> lock(refresh_mutex);
            for (auto const& item : active_refreshes) pending.push_back(item.second);
        }
        auto deadline = steady_clock::now() + seconds(60);
        for (auto const& task : pending)
        {
            if (task.valid() && task.wait_until(deadline) != std::future_status::ready)
                throw hresult_error(HRESULT_FROM_WIN32(ERROR_TIMEOUT), L"等待 ECH 后台刷新结束超时，请稍后重试。");
        }

        {
            std::lock_guard<std::mutex> lock(cache_mutex);
            cached_ech_config.clear();
            ech_config_created = {};
            ech_refresh_retry_after = {};
            ech_disk_loaded = true;
            ++ech_config_generation;
            ip_cache.clear();
            ip_disk_loaded = true;
        }
        {
            std::lock_guard<std::mutex> lock(refresh_mutex);
            refresh_failures.clear();
            refresh_backoff_until.clear();
        }
        {
            std::lock_guard<std::mutex> lock(ip_history_mutex);
            ip_history.clear();
        }
        {
            std::lock_guard<std::mutex> lock(connection_pool_mutex);
            connection_pool.clear();
        }

        auto folder = Windows::Storage::ApplicationData::Current().LocalFolder();
        for (auto const* name : { L"Bangumi-ech-config-cache-v1.json", L"Bangumi-ech-config-cache-v1.json.tmp",
                                  L"Bangumi-target-ip-cache-v1.json", L"Bangumi-target-ip-cache-v1.json.tmp" })
        {
            auto item = folder.TryGetItemAsync(name).get();
            if (item) item.DeleteAsync(Windows::Storage::StorageDeleteOption::PermanentDelete).get();
        }
    }

    IAsyncOperation<hstring> EchHttpClient::SendAsync(hstring const& url, hstring const& method, hstring const& headersJson, Windows::Storage::Streams::IBuffer const& body, bool enableEch, Windows::Foundation::TimeSpan const& timeout, hstring const& excludedIp)
    {
        winrt::com_array<uint8_t> bytes;
        if (body && body.Length()) Windows::Security::Cryptography::CryptographicBuffer::CopyToByteArray(body, bytes);
        auto timeout_ms = timeout.count() <= 0 ? 30000u : static_cast<uint32_t>((std::min<int64_t>)(timeout.count() / 10000, 300000));
        auto canceled = std::make_shared<std::atomic<bool>>(false);
        auto operation = request_async(utf8(url), utf8(method), utf8(headersJson), std::string(bytes.begin(), bytes.end()), enableEch, timeout_ms, utf8(excludedIp), canceled);
        return operation;
    }
}
