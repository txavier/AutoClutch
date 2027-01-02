using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AutoClutch.Repo.Core;

namespace AutoClutch.Repo.Core.OData;

/// <summary>
/// An <see cref="IRepository{TEntity, TKey}"/> backed by a remote OData v4 endpoint.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Query"/> returns an <see cref="IQueryable{TEntity}"/> whose expressions are
/// translated to OData query options (<c>$filter</c>, <c>$orderby</c>, <c>$top</c>, <c>$skip</c>,
/// <c>$count</c>) by <see cref="ODataQueryExpression"/> and executed with the supplied
/// <see cref="HttpClient"/>. Only OData-translatable LINQ is accepted; unsupported operators throw
/// <see cref="NotSupportedException"/> rather than evaluating in memory. Enumerating a query is
/// synchronous; <see cref="ListAsync"/> is the async path.
/// </para>
/// <para>
/// CRUD calls the endpoint directly (GET/POST/PATCH/DELETE) and accepts any entity shape — no OData
/// client attributes are required. Failures other than a 404 are recorded on
/// <see cref="ErrorService"/> instead of thrown; check <see cref="IErrorService.HasErrors"/> to
/// tell a real result from a failed call. Parent-scoped lookups, parent-scoped queries, audit
/// payloads, and cross-call transactions are not supported and keep the repository contract's
/// <see cref="NotSupportedException"/> defaults.
/// </para>
/// </remarks>
public sealed class ODataRepository<TEntity, TKey> : IRepository<TEntity, TKey>
    where TEntity : class
    where TKey : notnull
{
    private const int MaximumErrorBodyLength = 500;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _httpClient;
    private readonly Func<TEntity, TKey>? _keySelector;
    private readonly IErrorService _errorService;

    /// <param name="serviceRoot">Base URI of the OData service, ending at the route prefix (for example <c>https://host/odata/</c>).</param>
    /// <param name="entitySetName">The entity set to address (for example <c>Products</c>).</param>
    /// <param name="httpClient">The configured client; the host supplies authentication headers and lifetime.</param>
    /// <param name="keySelector">
    /// Optional reader for an entity's key. When supplied, <see cref="AddWithKeyAsync"/> takes the key
    /// from the returned entity; when omitted it parses the response <c>Location</c> header.
    /// </param>
    /// <param name="errorService">
    /// Where request failures are recorded. When omitted the repository creates its own
    /// <see cref="ErrorService"/>, readable through <see cref="ErrorService"/>.
    /// </param>
    public ODataRepository(
        Uri serviceRoot,
        string entitySetName,
        HttpClient httpClient,
        Func<TEntity, TKey>? keySelector = null,
        IErrorService? errorService = null)
    {
        ArgumentNullException.ThrowIfNull(serviceRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySetName);
        ArgumentNullException.ThrowIfNull(httpClient);

        if (serviceRoot.Scheme != Uri.UriSchemeHttp && serviceRoot.Scheme != Uri.UriSchemeHttps)
        {
            throw new ArgumentException("The OData service root must be an http or https URI.", nameof(serviceRoot));
        }

        ServiceRoot = serviceRoot.AbsoluteUri.EndsWith('/')
            ? serviceRoot
            : new Uri(serviceRoot.AbsoluteUri + "/");
        EntitySetName = ValidateEntitySetName(entitySetName);
        _httpClient = httpClient;
        _keySelector = keySelector;
        _errorService = errorService ?? new ErrorService();
    }

    /// <summary>Creates a repository from a service root string.</summary>
    public ODataRepository(
        string serviceRoot,
        string entitySetName,
        HttpClient httpClient,
        Func<TEntity, TKey>? keySelector = null,
        IErrorService? errorService = null)
        : this(new Uri(serviceRoot), entitySetName, httpClient, keySelector, errorService)
    {
    }

    /// <summary>The service root every request is addressed against.</summary>
    public Uri ServiceRoot { get; }

    /// <summary>The entity set this repository addresses.</summary>
    public string EntitySetName { get; }

    /// <summary>Where this repository records request failures.</summary>
    public IErrorService ErrorService => _errorService;

    /// <summary>
    /// Returns a LINQ query over the entity set. Expressions are translated to OData query options
    /// and executed with the supplied client; enumerating the query issues a synchronous HTTP
    /// request, so prefer <see cref="ListAsync"/> where async is needed.
    /// </summary>
    public IQueryable<TEntity> Query() =>
        new ODataQuery<TEntity>(
            new ODataQueryProvider<TEntity>(EntitySetUri, FetchQuery, FetchCount, message => _errorService.AddError(message)));

    /// <summary>Fetches one entity by key, or returns <c>null</c> when the endpoint answers 404.</summary>
    public async Task<TEntity?> FindAsync(TKey key, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.GetAsync(KeyUri(key), cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!response.IsSuccessStatusCode)
        {
            await RecordFailureAsync("find", KeyUri(key), response, cancellationToken).ConfigureAwait(false);
            return null;
        }

        return await response.Content.ReadFromJsonAsync<TEntity>(JsonOptions, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Fetches the entity set asynchronously and returns the materialized entities.</summary>
    public async Task<IReadOnlyList<TEntity>> ListAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _httpClient.GetAsync(EntitySetUri, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                RecordFailure("list", EntitySetUri, response.StatusCode, response.ReasonPhrase, body);
                return [];
            }

            return ParseFeed(body);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            _errorService.AddError($"OData list from '{EntitySetUri}' failed: {exception.Message}");
            return [];
        }
    }

    /// <summary>Inserts an entity with POST and returns the entity the endpoint responded with.</summary>
    public async Task<TEntity> AddAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        using var response = await _httpClient
            .PostAsJsonAsync(EntitySetUri, entity, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await RecordFailureAsync("add", EntitySetUri, response, cancellationToken).ConfigureAwait(false);
            return entity;
        }

        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(body))
        {
            return entity;
        }

        try
        {
            return JsonSerializer.Deserialize<TEntity>(body, JsonOptions) ?? entity;
        }
        catch (JsonException)
        {
            return entity;
        }
    }

    /// <summary>
    /// Inserts an entity with POST and returns its key, taken from the response entity when a
    /// <c>keySelector</c> was supplied, otherwise parsed from the response <c>Location</c> header.
    /// Records an error and returns <c>default</c> when the key cannot be determined.
    /// </summary>
    public async Task<TKey> AddWithKeyAsync(TEntity entity, string? auditData = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        using var response = await _httpClient
            .PostAsJsonAsync(EntitySetUri, entity, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            await RecordFailureAsync("add", EntitySetUri, response, cancellationToken).ConfigureAwait(false);
            return default!;
        }

        if (_keySelector is not null)
        {
            var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    var created = JsonSerializer.Deserialize<TEntity>(body, JsonOptions);
                    if (created is not null)
                    {
                        return _keySelector(created);
                    }
                }
                catch (JsonException)
                {
                    // Fall through to the entity passed in.
                }
            }

            return _keySelector(entity);
        }

        if (response.Headers.Location is { } location && TryParseKeyFromLocation(location, out var key))
        {
            return key;
        }

        _errorService.AddError(
            $"OData add to '{EntitySetUri}' succeeded but the new key could not be determined; supply a keySelector or return a Location header.");
        return default!;
    }

    /// <summary>Updates an entity with PATCH. Returns <c>false</c> when the endpoint answers 404 or the update fails.</summary>
    public async Task<bool> UpdateAsync(TKey key, TEntity entity, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entity);

        using var response = await _httpClient
            .PatchAsJsonAsync(KeyUri(key), entity, JsonOptions, cancellationToken)
            .ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await RecordFailureAsync("update", KeyUri(key), response, cancellationToken).ConfigureAwait(false);
        return false;
    }

    /// <summary>Deletes an entity. Returns <c>false</c> when the endpoint answers 404 or the delete fails.</summary>
    public async Task<bool> DeleteAsync(TKey key, CancellationToken cancellationToken = default)
    {
        using var response = await _httpClient.DeleteAsync(KeyUri(key), cancellationToken).ConfigureAwait(false);
        if (response.IsSuccessStatusCode)
        {
            return true;
        }

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }

        await RecordFailureAsync("delete", KeyUri(key), response, cancellationToken).ConfigureAwait(false);
        return false;
    }

    private Uri EntitySetUri => new(ServiceRoot, EntitySetName);

    private Uri KeyUri(TKey key) => new(ServiceRoot, $"{EntitySetName}({ODataKeyFormatter.Format(key)})");

    private static string ValidateEntitySetName(string entitySetName)
    {
        var trimmed = entitySetName.Trim('/');
        if (trimmed.Length == 0)
        {
            throw new ArgumentException("The OData entity set name must not be empty.", nameof(entitySetName));
        }

        if (Uri.TryCreate(trimmed, UriKind.Absolute, out _) ||
            trimmed.IndexOfAny(['?', '#', '\\', ':', '%']) >= 0)
        {
            throw new ArgumentException(
                "The OData entity set name must be a relative path without query, fragment, or escape characters.",
                nameof(entitySetName));
        }

        foreach (var character in trimmed)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                throw new ArgumentException(
                    "The OData entity set name must not contain whitespace or control characters.",
                    nameof(entitySetName));
            }
        }

        foreach (var segment in trimmed.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
            {
                throw new ArgumentException(
                    "The OData entity set name must not contain empty or traversal segments.",
                    nameof(entitySetName));
            }
        }

        return trimmed;
    }

    private IReadOnlyList<TEntity> FetchQuery(Uri uri)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = _httpClient.SendAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                RecordFailure("query", uri, response.StatusCode, response.ReasonPhrase, body);
                return [];
            }

            return ParseFeed(body);
        }
        catch (Exception exception)
        {
            _errorService.AddError($"OData query at '{uri}' failed: {exception.Message}");
            return [];
        }
    }

    private long FetchCount(Uri uri)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, uri);
            using var response = _httpClient.SendAsync(request).ConfigureAwait(false).GetAwaiter().GetResult();
            var body = response.Content.ReadAsStringAsync().ConfigureAwait(false).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                RecordFailure("count", uri, response.StatusCode, response.ReasonPhrase, body);
                return 0;
            }

            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object &&
                document.RootElement.TryGetProperty("@odata.count", out var countElement) &&
                countElement.TryGetInt64(out var count))
            {
                return count;
            }

            _errorService.AddError($"OData count at '{uri}' did not include an '@odata.count' value.");
            return 0;
        }
        catch (Exception exception)
        {
            _errorService.AddError($"OData count at '{uri}' failed: {exception.Message}");
            return 0;
        }
    }

    private IReadOnlyList<TEntity> ParseFeed(string body)
    {
        var entities = new List<TEntity>();
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object ||
                !document.RootElement.TryGetProperty("value", out var valueElement) ||
                valueElement.ValueKind != JsonValueKind.Array)
            {
                _errorService.AddError($"OData response from '{EntitySetUri}' did not contain a 'value' array.");
                return entities;
            }

            foreach (var element in valueElement.EnumerateArray())
            {
                var entity = element.Deserialize<TEntity>(JsonOptions);
                if (entity is not null)
                {
                    entities.Add(entity);
                }
            }
        }
        catch (JsonException exception)
        {
            _errorService.AddError($"OData response from '{EntitySetUri}' was not valid JSON: {exception.Message}");
            return [];
        }

        return entities;
    }

    private bool TryParseKeyFromLocation(Uri location, out TKey key)
    {
        key = default!;
        var path = Uri.UnescapeDataString(location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString);
        var open = path.IndexOf('(');
        var close = path.LastIndexOf(')');
        if (open < 0 || close <= open)
        {
            return false;
        }

        var literal = path[(open + 1)..close];
        if (literal.Contains('=') || literal.Contains(','))
        {
            return false;
        }

        if (literal.Length >= 2 && literal[0] == '\'' && literal[^1] == '\'')
        {
            literal = literal[1..^1].Replace("''", "'", StringComparison.Ordinal);
        }

        try
        {
            key = ParseKey(literal);
            return true;
        }
        catch (Exception exception) when (exception is FormatException or InvalidCastException or OverflowException)
        {
            return false;
        }
    }

    private static TKey ParseKey(string literal)
    {
        var target = Nullable.GetUnderlyingType(typeof(TKey)) ?? typeof(TKey);
        if (target == typeof(string))
        {
            return (TKey)(object)literal;
        }

        if (target == typeof(Guid))
        {
            return (TKey)(object)Guid.Parse(literal);
        }

        return (TKey)Convert.ChangeType(literal, target, CultureInfo.InvariantCulture);
    }

    private async Task RecordFailureAsync(string operation, Uri resource, HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var body = await ReadBodyAsync(response, cancellationToken).ConfigureAwait(false);
        RecordFailure(operation, resource, response.StatusCode, response.ReasonPhrase, body);
    }

    private void RecordFailure(string operation, Uri resource, HttpStatusCode statusCode, string? reasonPhrase, string body)
    {
        if (body.Length > MaximumErrorBodyLength)
        {
            body = body[..MaximumErrorBodyLength];
        }

        _errorService.AddError(
            $"OData {operation} at '{resource}' failed with status {(int)statusCode} ({reasonPhrase}). {body}".Trim());
    }

    private static async Task<string> ReadBodyAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException or ObjectDisposedException)
        {
            return string.Empty;
        }
    }
}
