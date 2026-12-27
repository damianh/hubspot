using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using DamianH.HubSpot.MockServer.Core;
using DamianH.HubSpot.MockServer.Repositories.CrmCard;
using DamianH.HubSpot.MockServer.Storage;
using DamianH.HubSpot.MockServer.Webhooks;
using Microsoft.AspNetCore.Http;

namespace DamianH.HubSpot.MockServer.Extensions;

public sealed class ExtensionFetchProxy
{
    public const int MaxConcurrentPerApp = 20;
    public const int DefaultTimeoutMs = 15_000;
    public const int MaxTimeoutMs = 120_000;
    public const int MaxBodyBytes = 1024 * 1024; // 1 MB

    private readonly PortalConcurrencyGate _gate;
    private readonly UiExtensionRegistry _registry;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly HubSpotSimulatorOptions _options;
    private readonly TimeProvider _timeProvider;
    private readonly CrmRecordStore _records;
    private readonly CrmCardRepository _crmCards;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _appConcurrency = new(StringComparer.OrdinalIgnoreCase);

    internal ExtensionFetchProxy(
        PortalConcurrencyGate gate,
        UiExtensionRegistry registry,
        IHttpClientFactory httpClientFactory,
        HubSpotSimulatorOptions options,
        TimeProvider timeProvider,
        CrmRecordStore records,
        CrmCardRepository crmCards)
    {
        _gate = gate;
        _registry = registry;
        _httpClientFactory = httpClientFactory;
        _options = options;
        _timeProvider = timeProvider;
        _records = records;
        _crmCards = crmCards;
    }

    public async Task<ExtensionProxyResponse> ExecuteFetchAsync(ExtensionProxyRequest req, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        UiExtensionApp? app;
        using (await _gate.EnterReadAsync(ct))
        {
            app = _registry.GetApp(req.AppId);
        }

        if (app is null)
        {
            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status404NotFound,
                Ok = false,
                Error = $"Unknown extension app '{req.AppId}'.",
                ErrorSource = "proxy"
            });
        }

        if (!Uri.TryCreate(req.Url, UriKind.Absolute, out var targetUri) ||
            (targetUri.Scheme != Uri.UriSchemeHttp && targetUri.Scheme != Uri.UriSchemeHttps))
        {
            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status400BadRequest,
                Ok = false,
                Error = "Target URL must be an absolute http(s) URL.",
                ErrorSource = "proxy"
            });
        }

        if (!IsUrlPermitted(app, targetUri))
        {
            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status403Forbidden,
                Ok = false,
                Error = $"URL '{targetUri}' is not permitted by app '{app.AppId}' permittedUrls.fetch.",
                ErrorSource = "proxy"
            });
        }

        if (req.Body is not null && Encoding.UTF8.GetByteCount(req.Body) > MaxBodyBytes)
        {
            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status413PayloadTooLarge,
                Ok = false,
                Error = $"Request body exceeds HubSpot hubspot.fetch() limit of {MaxBodyBytes} bytes.",
                ErrorSource = "proxy"
            });
        }

        var sem = _appConcurrency.GetOrAdd(app.AppId, _ => new SemaphoreSlim(MaxConcurrentPerApp, MaxConcurrentPerApp));
        if (!await sem.WaitAsync(0, ct))
        {
            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status429TooManyRequests,
                Ok = false,
                Error = $"App '{app.AppId}' exceeded {MaxConcurrentPerApp} concurrent hubspot.fetch() requests.",
                ErrorSource = "proxy"
            });
        }

        try
        {
            var enrichedUrl = AppendHubSpotQueryParams(targetUri, app.AppId, req.UserId, req.UserEmail);
            var timeoutMs = Math.Clamp(req.TimeoutMs ?? DefaultTimeoutMs, 100, MaxTimeoutMs);
            var method = new HttpMethod(string.IsNullOrWhiteSpace(req.Method) ? "GET" : req.Method.ToUpperInvariant());

            Exception? lastException = null;

            for (var attempt = 1; attempt <= 2; attempt++)
            {
                var (response, shouldRetry, error) = await TrySendAttemptAsync(
                    method,
                    enrichedUrl,
                    app.ClientSecret,
                    req,
                    timeoutMs,
                    attempt,
                    sw,
                    ct);

                if (response is not null)
                {
                    return response;
                }

                lastException = error;
                if (!shouldRetry)
                {
                    break;
                }
            }

            return LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status502BadGateway,
                Ok = false,
                Error = lastException?.Message ?? "No upstream response.",
                ErrorSource = "proxy"
            });
        }
        finally
        {
            sem.Release();
        }
    }

    private async Task<(ExtensionProxyResponse? Response, bool ShouldRetry, Exception? Error)> TrySendAttemptAsync(
        HttpMethod method,
        string enrichedUrl,
        string clientSecret,
        ExtensionProxyRequest req,
        int timeoutMs,
        int attempt,
        Stopwatch sw,
        CancellationToken ct)
    {
        using var attemptTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        attemptTimeoutCts.CancelAfter(timeoutMs);

        using var httpReq = BuildProxiedRequest(method, enrichedUrl, clientSecret, req.Headers, req.Body);
        try
        {
            var client = _httpClientFactory.CreateClient("HubSpotExtensionProxy");
            using var upstream = await client.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, attemptTimeoutCts.Token);

            if ((int)upstream.StatusCode >= 500 && attempt == 1)
            {
                return (null, true, null);
            }

            // Enforce 1 MB response body cap & keep timeout active through the body read
            var bytes = await ReadCappedAsync(upstream.Content, MaxBodyBytes + 1, attemptTimeoutCts.Token);
            if (bytes.Length > MaxBodyBytes)
            {
                return (LogAndReturn(req, sw, new ExtensionProxyResponse
                {
                    Status = StatusCodes.Status413PayloadTooLarge,
                    Ok = false,
                    Error = $"Response body exceeded HubSpot hubspot.fetch() limit of {MaxBodyBytes} bytes.",
                    ErrorSource = "proxy"
                }), false, null);
            }

            var bodyText = Encoding.UTF8.GetString(bytes);
            return (LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = (int)upstream.StatusCode,
                Ok = upstream.IsSuccessStatusCode,
                Body = bodyText,
                ErrorSource = upstream.IsSuccessStatusCode ? null : "upstream"
            }), false, null);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (LogAndReturn(req, sw, new ExtensionProxyResponse
            {
                Status = StatusCodes.Status504GatewayTimeout,
                Ok = false,
                Error = $"hubspot.fetch() timed out after {timeoutMs}ms.",
                ErrorSource = "proxy"
            }), false, null);
        }
        catch (HttpRequestException ex)
        {
            if (attempt == 2)
            {
                return (LogAndReturn(req, sw, new ExtensionProxyResponse
                {
                    Status = StatusCodes.Status502BadGateway,
                    Ok = false,
                    Error = $"Upstream connection failed: {ex.Message}",
                    ErrorSource = "proxy"
                }), false, ex);
            }

            return (null, true, ex);
        }
    }

    public async Task<List<object>> FetchLegacyCardsForRecordAsync(
        string objectTypeId,
        string objectId,
        CancellationToken ct = default)
    {
        var results = new List<object>();
        var pendingFetches = new List<(string AppId, string CardId, string Title, string TargetUrl, string FullUri, string Secret)>();

        using (await _gate.EnterReadAsync(ct))
        {
            var record = _records.TryGet(objectTypeId, objectId);
            var allCardsByApp = _crmCards.GetAllCardsByApp();

            foreach (var (appId, cards) in allCardsByApp)
            {
                var secret = _registry.GetApp(appId)?.ClientSecret ?? "sim-extension-secret";
                foreach (var card in cards)
                {
                    var cardId = card.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    var title = card.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "CRM Card" : "CRM Card";

                    if (!card.TryGetProperty("fetch", out var fetchEl) ||
                        !fetchEl.TryGetProperty("targetUrl", out var urlEl) ||
                        string.IsNullOrWhiteSpace(urlEl.GetString()))
                    {
                        continue;
                    }

                    // Check objectTypes filter on the legacy card
                    var matchedProps = new List<string>();
                    if (fetchEl.TryGetProperty("objectTypes", out var otArr) && otArr.ValueKind == JsonValueKind.Array)
                    {
                        var matched = false;
                        foreach (var ot in otArr.EnumerateArray())
                        {
                            var name = ot.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                            if (string.Equals(_registry.NormalizeObjectType(name), objectTypeId, StringComparison.OrdinalIgnoreCase))
                            {
                                matched = true;
                                if (ot.TryGetProperty("propertiesToSend", out var pArr) && pArr.ValueKind == JsonValueKind.Array)
                                {
                                    matchedProps.AddRange(pArr.EnumerateArray().Select(p => p.GetString()!).Where(p => !string.IsNullOrWhiteSpace(p)));
                                }
                            }
                        }

                        if (!matched) continue;
                    }

                    var targetUrl = urlEl.GetString()!;
                    try
                    {
                        var uriBuilder = new UriBuilder(targetUrl);
                        var qs = new List<string>();
                        if (!string.IsNullOrWhiteSpace(uriBuilder.Query))
                            qs.Add(uriBuilder.Query.TrimStart('?'));

                        qs.Add($"userId=1");
                        qs.Add($"userEmail=sim@local.hubspot.test");
                        qs.Add($"associatedObjectId={Uri.EscapeDataString(objectId)}");
                        qs.Add($"associatedObjectType={Uri.EscapeDataString(objectTypeId)}");
                        qs.Add($"portalId={_options.PortalId}");

                        if (record is not null)
                        {
                            foreach (var prop in matchedProps)
                            {
                                var val = record.GetEffectivePropertyValue(prop);
                                if (val is not null)
                                    qs.Add($"{Uri.EscapeDataString(prop)}={Uri.EscapeDataString(val)}");
                            }
                        }

                        uriBuilder.Query = string.Join("&", qs);
                        pendingFetches.Add((appId, cardId, title, targetUrl, uriBuilder.Uri.ToString(), secret));
                    }
                    catch (Exception ex)
                    {
                        results.Add(new
                        {
                            appId,
                            cardId,
                            title,
                            status = 502,
                            ok = false,
                            data = (object?)null,
                            error = ex.Message
                        });
                    }
                }
            }
        }

        foreach (var (appId, cardId, title, targetUrl, fullUri, secret) in pendingFetches)
        {
            var sw = Stopwatch.StartNew();
            try
            {
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
                var sig = WebhookSignatureV3.Compute(secret, "GET", fullUri, string.Empty, timestamp);

                using var httpReq = new HttpRequestMessage(HttpMethod.Get, fullUri);
                httpReq.Headers.TryAddWithoutValidation("X-HubSpot-Signature-v3", sig);
                httpReq.Headers.TryAddWithoutValidation("X-HubSpot-Request-Timestamp", timestamp);
                httpReq.Headers.TryAddWithoutValidation("X-HubSpot-Signature-Version", "v3");

                var client = _httpClientFactory.CreateClient("HubSpotExtensionProxy");
                using var resp = await client.SendAsync(httpReq, ct);
                var body = await resp.Content.ReadAsStringAsync(ct);

                JsonElement? parsed = null;
                if (resp.IsSuccessStatusCode && !string.IsNullOrWhiteSpace(body))
                {
                    parsed = JsonSerializer.Deserialize<JsonElement>(body);
                }

                using (await _gate.EnterReadAsync(CancellationToken.None))
                {
                    _registry.AddLog(new ExtensionLogEntry
                    {
                        Id = Guid.NewGuid().ToString("N")[..12],
                        Timestamp = _timeProvider.GetUtcNow(),
                        AppId = appId,
                        ExtensionUid = cardId,
                        Kind = "legacy_card",
                        Level = resp.IsSuccessStatusCode ? "info" : "warn",
                        Message = $"Legacy CRM Card '{title}' fetched from {targetUrl}",
                        Method = "GET",
                        TargetUrl = fullUri,
                        StatusCode = (int)resp.StatusCode,
                        DurationMs = sw.ElapsedMilliseconds
                    });
                }

                results.Add(new
                {
                    appId,
                    cardId,
                    title,
                    status = (int)resp.StatusCode,
                    ok = resp.IsSuccessStatusCode,
                    data = parsed,
                    error = resp.IsSuccessStatusCode ? null : body
                });
            }
            catch (Exception ex)
            {
                results.Add(new
                {
                    appId,
                    cardId,
                    title,
                    status = 502,
                    ok = false,
                    data = (object?)null,
                    error = ex.Message
                });
            }
        }

        return results;
    }

    private bool IsUrlPermitted(UiExtensionApp app, Uri targetUri)
    {
        if (!string.IsNullOrEmpty(targetUri.UserInfo))
        {
            return false;
        }

        if (_options.AllowLocalhostExtensionFetch && app.AllowLocalhostFetch && targetUri.IsLoopback)
        {
            return true;
        }

        foreach (var entry in app.PermittedFetchUrls)
        {
            if (string.IsNullOrWhiteSpace(entry) ||
                !Uri.TryCreate(entry, UriKind.Absolute, out var allowedUri) ||
                (allowedUri.Scheme != Uri.UriSchemeHttp && allowedUri.Scheme != Uri.UriSchemeHttps))
            {
                continue;
            }

            if (!string.Equals(targetUri.Scheme, allowedUri.Scheme, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(targetUri.Host, allowedUri.Host, StringComparison.OrdinalIgnoreCase) ||
                targetUri.Port != allowedUri.Port)
            {
                continue;
            }

            var allowedPath = allowedUri.AbsolutePath;
            if (string.IsNullOrEmpty(allowedPath) || allowedPath == "/")
            {
                return true;
            }

            var targetPath = targetUri.AbsolutePath;
            var normalizedAllowed = allowedPath.TrimEnd('/');
            if (string.Equals(targetPath, normalizedAllowed, StringComparison.Ordinal) ||
                targetPath.StartsWith(normalizedAllowed + "/", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private string AppendHubSpotQueryParams(Uri targetUri, string appId, string? userId, string? userEmail)
    {
        var ub = new UriBuilder(targetUri);
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(ub.Query))
            parts.Add(ub.Query.TrimStart('?'));

        parts.Add($"userId={Uri.EscapeDataString(string.IsNullOrWhiteSpace(userId) ? "1" : userId)}");
        parts.Add($"portalId={_options.PortalId}");
        parts.Add($"userEmail={Uri.EscapeDataString(string.IsNullOrWhiteSpace(userEmail) ? "sim@local.hubspot.test" : userEmail)}");
        parts.Add($"appId={Uri.EscapeDataString(appId)}");

        ub.Query = string.Join("&", parts);
        return ub.Uri.ToString();
    }

    private HttpRequestMessage BuildProxiedRequest(
        HttpMethod method,
        string fullUri,
        string clientSecret,
        Dictionary<string, string>? clientHeaders,
        string? body)
    {
        var msg = new HttpRequestMessage(method, fullUri);

        // Strip ALL client headers EXCEPT Authorization (HubSpot hubspot.fetch() spec)
        if (clientHeaders is not null)
        {
            foreach (var (k, v) in clientHeaders)
            {
                if (string.Equals(k, "Authorization", StringComparison.OrdinalIgnoreCase))
                {
                    msg.Headers.TryAddWithoutValidation("Authorization", v);
                }
            }
        }

        var sendBody = !string.IsNullOrEmpty(body) && method != HttpMethod.Get && method != HttpMethod.Head;
        var signedBody = sendBody ? body! : string.Empty;
        if (sendBody)
        {
            msg.Content = new StringContent(signedBody, Encoding.UTF8, "application/json");
        }

        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture);
        var signature = WebhookSignatureV3.Compute(clientSecret, method.Method, fullUri, signedBody, timestamp);

        msg.Headers.TryAddWithoutValidation("X-HubSpot-Signature-v3", signature);
        msg.Headers.TryAddWithoutValidation("X-HubSpot-Request-Timestamp", timestamp);
        msg.Headers.TryAddWithoutValidation("X-HubSpot-Signature-Version", "v3");
        msg.Headers.TryAddWithoutValidation("User-Agent", "HubSpot-Simulator-UI-Extensions/1.0");

        return msg;
    }

    private static async Task<byte[]> ReadCappedAsync(HttpContent content, int maxBytes, CancellationToken ct)
    {
        await using var stream = await content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        var total = 0;
        while (true)
        {
            var read = await stream.ReadAsync(buffer, ct);
            if (read == 0) break;
            total += read;
            if (total > maxBytes)
            {
                await ms.WriteAsync(buffer.AsMemory(0, Math.Max(0, maxBytes - (total - read))), ct);
                ms.WriteByte(0); // signal overflow (> MaxBodyBytes)
                break;
            }
            await ms.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return ms.ToArray();
    }

    private ExtensionProxyResponse LogAndReturn(ExtensionProxyRequest req, Stopwatch sw, ExtensionProxyResponse resp)
    {
        using (_gate.EnterRead())
        {
            _registry.AddLog(new ExtensionLogEntry
            {
                Id = Guid.NewGuid().ToString("N")[..12],
                Timestamp = _timeProvider.GetUtcNow(),
                AppId = req.AppId,
                ExtensionUid = req.ExtensionUid,
                Kind = "fetch",
                Level = resp.Ok ? "info" : "warn",
                Message = resp.Ok ? $"{req.Method} {req.Url} -> {resp.Status}" : (resp.Error ?? $"{req.Method} {req.Url} -> {resp.Status}"),
                Method = req.Method,
                TargetUrl = req.Url,
                StatusCode = resp.Status,
                DurationMs = sw.ElapsedMilliseconds,
                ErrorSource = resp.ErrorSource
            });
        }

        return resp;
    }
}
