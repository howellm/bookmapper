using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using BookMapper.Shared;
using Microsoft.AspNetCore.Components;

namespace BookMapper.Web.Services;

/// <summary>An API call that failed. <see cref="Messages"/> are ready to show to the person.</summary>
public sealed class ApiException(HttpStatusCode? status, IReadOnlyList<string> messages)
    : Exception(string.Join(" ", messages))
{
    public HttpStatusCode? Status { get; } = status;
    public IReadOnlyList<string> Messages { get; } = messages;
    /// <summary>Field name → messages, for showing validation errors beside the right input.</summary>
    public IReadOnlyDictionary<string, string[]> FieldErrors { get; init; } = new Dictionary<string, string[]>();
}

/// <summary>The problem+json body ASP.NET Core sends with errors.</summary>
public sealed class ApiProblem
{
    public string? Title { get; set; }
    public string? Detail { get; set; }
    public Dictionary<string, string[]> Errors { get; set; } = [];

    public static async Task<ApiProblem> ReadAsync(HttpResponseMessage response)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<ApiProblem>() ?? new ApiProblem();
        }
        catch
        {
            return new ApiProblem();
        }
    }
}

/// <summary>Typed access to the BookMapper API. Signed-in calls carry the bearer token; an expired
/// session sends the person to the sign-in page and brings them back afterwards.</summary>
public sealed class ApiClient(HttpClient http, AuthService auth, NavigationManager navigation)
{
    public const string OfflineMessage =
        "Couldn't reach the BookMapper server. It may be waking up (the free hosting sleeps when idle), so try again in a moment.";

    // Library

    public Task<List<BookDto>> GetBooksAsync() => SendAsync<List<BookDto>>(HttpMethod.Get, "api/books");

    public Task<BookDto?> GetBookAsync(Guid id) => SendOrNullAsync<BookDto>(HttpMethod.Get, $"api/books/{id}");

    public Task<BookDto> SaveBookAsync(Guid id, BookFields book) => SendAsync<BookDto>(HttpMethod.Put, $"api/books/{id}", book);

    public Task DeleteBookAsync(Guid id) => SendAsync(HttpMethod.Delete, $"api/books/{id}");

    // Lookup

    public Task<BookFields?> LookupIsbnAsync(string isbn13) =>
        SendOrNullAsync<BookFields>(HttpMethod.Get, $"api/lookup/isbn/{Uri.EscapeDataString(isbn13)}");

    public Task<List<BookFields>> SearchAsync(string title, string author) =>
        SendAsync<List<BookFields>>(HttpMethod.Get,
            $"api/lookup/search?title={Uri.EscapeDataString(title)}&author={Uri.EscapeDataString(author)}");

    // Account

    public Task<ProfileDto> GetProfileAsync() => SendAsync<ProfileDto>(HttpMethod.Get, "api/account/profile");

    public Task<ProfileDto> SaveProfileAsync(UpdateProfileRequest request) =>
        SendAsync<ProfileDto>(HttpMethod.Put, "api/account/profile", request);

    public Task DeleteAccountAsync() => SendAsync(HttpMethod.Delete, "api/account");

    // Public

    public Task<ShelfDto?> GetShelfAsync(string handle) =>
        SendOrNullAsync<ShelfDto>(HttpMethod.Get, $"api/shelves/{Uri.EscapeDataString(handle)}", signedIn: false);

    // Plumbing

    private async Task<T> SendAsync<T>(HttpMethod method, string url, object? body = null, bool signedIn = true)
    {
        using var response = await SendCheckedAsync(method, url, body, signedIn);
        return (await response.Content.ReadFromJsonAsync<T>())!;
    }

    private async Task SendAsync(HttpMethod method, string url, object? body = null, bool signedIn = true)
    {
        using var response = await SendCheckedAsync(method, url, body, signedIn);
    }

    /// <summary>Like SendAsync, but a 404 means "there isn't one" rather than an error.</summary>
    private async Task<T?> SendOrNullAsync<T>(HttpMethod method, string url, bool signedIn = true) where T : class
    {
        try
        {
            return await SendAsync<T>(method, url, null, signedIn);
        }
        catch (ApiException e) when (e.Status == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    private async Task<HttpResponseMessage> SendCheckedAsync(HttpMethod method, string url, object? body, bool signedIn)
    {
        using var request = new HttpRequestMessage(method, url);
        if (body is not null) request.Content = JsonContent.Create(body, body.GetType());
        if (signedIn)
        {
            var token = await auth.GetAccessTokenAsync() ?? throw await SessionEndedAsync();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request);
        }
        catch (HttpRequestException)
        {
            throw new ApiException(null, [OfflineMessage]);
        }

        if (response.IsSuccessStatusCode) return response;
        using (response)
        {
            if (response.StatusCode == HttpStatusCode.Unauthorized && signedIn) throw await SessionEndedAsync();

            var problem = await ApiProblem.ReadAsync(response);
            var messages = response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => ["That's a lot of requests at once. Wait a minute and try again."],
                HttpStatusCode.NotFound => ["Not found."],
                _ when problem.Errors.Count > 0 => problem.Errors.Values.SelectMany(m => m).ToList(),
                _ => [problem.Title ?? "Something went wrong. Try again."],
            };
            throw new ApiException(response.StatusCode, messages) { FieldErrors = problem.Errors };
        }
    }

    private async Task<ApiException> SessionEndedAsync()
    {
        await auth.LogoutAsync();
        var returnUrl = navigation.ToBaseRelativePath(navigation.Uri);
        navigation.NavigateTo($"login?returnUrl={Uri.EscapeDataString(returnUrl)}");
        return new ApiException(HttpStatusCode.Unauthorized, ["Your session ended. Sign in again."]);
    }
}
