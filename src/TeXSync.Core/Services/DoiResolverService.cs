// SPDX-License-Identifier: Apache-2.0
using System.Net.Http.Headers;
using System.Text.Json;

namespace TeXSync.Core.Services;

public sealed record ResolvedDoi(string? Bibtex, string Title, string Author, string Year, string Publication, string Doi);

public sealed class DoiResolverService
{
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(15),
        MaxResponseContentBufferSize = 512 * 1024,
    };

    public async Task<ResolvedDoi> ResolveAsync(string value, CancellationToken cancellationToken = default)
    {
        var doi = value.Trim();
        const string prefix = "https://doi.org/";
        if (doi.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) doi = doi[prefix.Length..];
        if (doi.Length > 500 || !doi.StartsWith("10.", StringComparison.Ordinal) || !doi.Contains('/') ||
            doi.Any(char.IsWhiteSpace))
            throw new ArgumentException("Escribe un DOI válido.", nameof(value));

        var encoded = Uri.EscapeDataString(doi);
        var target = new Uri(prefix + encoded);
        for (var redirects = 0; redirects < 4; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, target);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/x-bibtex"));
            using var response = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var bibtex = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (bibtex.TrimStart().StartsWith('@')) return new(bibtex, "", "", "", "", doi);
                break;
            }
            if (response.Headers.Location is not { } location || (int)response.StatusCode is < 300 or >= 400) break;
            var next = new Uri(target, location);
            if (next.Scheme != Uri.UriSchemeHttps || next.Host is not ("doi.org" or "api.crossref.org" or
                "data.crossref.org" or "api.datacite.org" or "data.datacite.org" or "data.crosscite.org")) break;
            target = next;
        }
        using var fallback = await Client.GetAsync("https://api.crossref.org/works/" + encoded, cancellationToken).ConfigureAwait(false);
        fallback.EnsureSuccessStatusCode();
        using var parsed = JsonDocument.Parse(await fallback.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
        var message = parsed.RootElement.GetProperty("message");
        var title = FirstString(message, "title");
        if (title.Length == 0) throw new InvalidOperationException("El DOI no devolvió un título.");
        var authors = message.TryGetProperty("author", out var list) && list.ValueKind == JsonValueKind.Array
            ? string.Join(" and ", list.EnumerateArray().Take(40).Select(author =>
                string.Join(", ", new[] { String(author, "family"), String(author, "given") }.Where(part => part.Length > 0))))
            : "";
        var year = message.TryGetProperty("issued", out var issued) && issued.TryGetProperty("date-parts", out var dates) &&
            dates.GetArrayLength() > 0 && dates[0].GetArrayLength() > 0 ? dates[0][0].ToString() : "";
        return new(null, title, authors, year, FirstString(message, "container-title"), doi);
    }

    private static string FirstString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Array && value.GetArrayLength() > 0
            ? value[0].GetString() ?? "" : "";

    private static string String(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
}
