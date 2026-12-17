using System.Net.Http;
using Clarify.Windows.Models;

namespace Clarify.Windows.Services;

public enum ApiKeyTestOutcome
{
    Valid,
    Invalid,
    OtherError,
    Unreachable
}

/// <summary>Asks a provider whether a key works, without spending anything: the model list, or
/// for OpenRouter (which lists models to anyone) the key's own details. Used by Settings and by
/// the guide.</summary>
public static class ApiKeyTester
{
    public static async Task<(ApiKeyTestOutcome Outcome, int StatusCode)> TestAsync(
        ApiProvider provider, string baseUrl, string apiKey,
        HttpMessageHandler? handler = null, CancellationToken cancellationToken = default)
    {
        try
        {
            var path = provider.Id == ApiProviders.OpenRouterId ? "key" : "models";
            using var client = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            client.Timeout = TimeSpan.FromSeconds(10);
            using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl.TrimEnd('/')}/{path}");
            OpenAIStreamingClient.SetAuthHeaders(request, baseUrl, apiKey);
            using var response = await client.SendAsync(request, cancellationToken);

            var status = (int)response.StatusCode;
            if (response.IsSuccessStatusCode)
                return (ApiKeyTestOutcome.Valid, status);
            // Google answers a wrong key with 400 ("API key not valid").
            if (status is 401 or 403 || (status == 400 && provider.Id == ApiProviders.GeminiId))
                return (ApiKeyTestOutcome.Invalid, status);
            return (ApiKeyTestOutcome.OtherError, status);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return (ApiKeyTestOutcome.Unreachable, 0);
        }
    }
}
