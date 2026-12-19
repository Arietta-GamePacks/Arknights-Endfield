using System;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;

namespace Endfield.Plugin;

public static class HttpJsonClient
{
    private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public static HttpClient Http => _http;

    public static string UserAgentValue { get; } =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";

    public static async Task<JsonElement> Json(string url, JsonObject? body, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, url);
                request.Headers.TryAddWithoutValidation("User-Agent", UserAgentValue);
                request.Headers.TryAddWithoutValidation("Accept", "application/json");
                if (body is not null)
                {
                    request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
                }
                using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);
                string text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode && string.IsNullOrWhiteSpace(text))
                {
                    last = new HttpRequestException($"HTTP {(int)response.StatusCode}");
                }
                else
                {
                    return JsonDocument.Parse(text).RootElement.Clone();
                }
            }
            catch (Exception ex)
            {
                last = ex;
            }
            if (attempt < 3)
            {
                await Task.Delay(400 + Random.Shared.Next(500), ct).ConfigureAwait(false);
            }
        }
        throw new InvalidOperationException(ProviderData.T("err.network", last?.Message ?? "unknown"));
    }
}
