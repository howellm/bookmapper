using System.Net;
using BookMapper.Shared;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.JSInterop;

namespace BookMapper.Web.Services;

public sealed record Session(string Email, string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt);

/// <summary>
/// Signs people in against the API's Identity endpoints and keeps the tokens in local storage, so a
/// refresh keeps them signed in. Access tokens last an hour and are renewed with the refresh token
/// shortly before they expire. Also tells Blazor's [Authorize] and AuthorizeView who is signed in.
/// </summary>
public sealed class AuthService(HttpClient http, IJSRuntime js) : AuthenticationStateProvider
{
    private const string StorageKey = "bookmapper.session";
    private static readonly TimeSpan RenewBefore = TimeSpan.FromMinutes(2);

    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    private Session? _session;
    private bool _loaded;

    public override async Task<AuthenticationState> GetAuthenticationStateAsync()
    {
        var session = await LoadAsync();
        var identity = session is null
            ? new ClaimsIdentity()
            : new ClaimsIdentity([new Claim(ClaimTypes.Name, session.Email), new Claim(ClaimTypes.Email, session.Email)], "bearer");
        return new AuthenticationState(new ClaimsPrincipal(identity));
    }

    public async Task<AuthResult> LoginAsync(string email, string password)
    {
        email = email.Trim();
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsJsonAsync("api/auth/login", new { email, password });
        }
        catch (HttpRequestException)
        {
            return AuthResult.Fail(ApiClient.OfflineMessage);
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ApiProblem.ReadAsync(response);
            return AuthResult.Fail(response.StatusCode switch
            {
                HttpStatusCode.TooManyRequests => "Too many attempts. Wait a minute and try again.",
                _ when problem.Detail == "LockedOut" => "Too many wrong passwords. Try again in a few minutes.",
                _ => "That email and password don't match an account.",
            });
        }

        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>();
        await SaveAsync(new Session(email, tokens!.AccessToken, tokens.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn)));
        return AuthResult.Ok;
    }

    /// <summary>Signs in to the shared demo account, which needs no password.</summary>
    public async Task<AuthResult> DemoAsync()
    {
        HttpResponseMessage response;
        try
        {
            response = await http.PostAsync("api/auth/demo", null);
        }
        catch (HttpRequestException)
        {
            return AuthResult.Fail(ApiClient.OfflineMessage);
        }
        if (!response.IsSuccessStatusCode)
        {
            return AuthResult.Fail(response.StatusCode == HttpStatusCode.TooManyRequests
                ? "Too many attempts. Wait a minute and try again."
                : (await ApiProblem.ReadAsync(response)).Title ?? "The demo isn't available right now. Try again in a moment.");
        }
        var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>();
        await SaveAsync(new Session(DemoAccount.Email, tokens!.AccessToken, tokens.RefreshToken, DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn)));
        return AuthResult.Ok;
    }

    /// <summary>Creates the account, then signs in with it.</summary>
    public async Task<AuthResult> RegisterAsync(string email, string password, string inviteCode)
    {
        email = email.Trim();
        HttpResponseMessage response;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/auth/register")
            {
                Content = JsonContent.Create(new { email, password }),
            };
            request.Headers.Add("X-Invite-Code", inviteCode.Trim());
            response = await http.SendAsync(request);
        }
        catch (HttpRequestException)
        {
            return AuthResult.Fail(ApiClient.OfflineMessage);
        }

        if (!response.IsSuccessStatusCode)
        {
            var problem = await ApiProblem.ReadAsync(response);
            if (response.StatusCode == HttpStatusCode.TooManyRequests && problem.Errors.Count == 0)
                return AuthResult.Fail("Too many attempts. Wait a minute and try again.");
            // Identity reports a taken email twice, once as a username and once as an email.
            var messages = problem.Errors
                .Where(e => e.Key != "DuplicateUserName")
                .SelectMany(e => e.Value)
                .DefaultIfEmpty("That account couldn't be created.")
                .ToArray();
            return AuthResult.Fail(messages);
        }
        return await LoginAsync(email, password);
    }

    public async Task LogoutAsync()
    {
        _session = null;
        _loaded = true;
        await js.InvokeVoidAsync("localStorage.removeItem", StorageKey);
        NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    /// <summary>A valid access token, renewed first if it is about to expire; null when signed out.</summary>
    public async Task<string?> GetAccessTokenAsync()
    {
        var session = await LoadAsync();
        if (session is null) return null;
        if (session.ExpiresAt - DateTimeOffset.UtcNow > RenewBefore) return session.AccessToken;

        await _refreshLock.WaitAsync();
        try
        {
            // Another request may have renewed it while this one waited.
            if (_session is { } current && current.ExpiresAt - DateTimeOffset.UtcNow > RenewBefore) return current.AccessToken;
            if (_session is null) return null;

            var response = await http.PostAsJsonAsync("api/auth/refresh", new { refreshToken = _session.RefreshToken });
            if (!response.IsSuccessStatusCode)
            {
                await LogoutAsync(); // the refresh token expired (after 30 days) or the account was deleted
                return null;
            }
            var tokens = await response.Content.ReadFromJsonAsync<TokenResponse>();
            await SaveAsync(_session with
            {
                AccessToken = tokens!.AccessToken,
                RefreshToken = tokens.RefreshToken,
                ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(tokens.ExpiresIn),
            });
            return _session!.AccessToken;
        }
        catch (HttpRequestException)
        {
            return session.AccessToken; // offline: let the request fail with its own error
        }
        finally
        {
            _refreshLock.Release();
        }
    }

    private async Task<Session?> LoadAsync()
    {
        if (_loaded) return _session;
        try
        {
            var json = await js.InvokeAsync<string?>("localStorage.getItem", StorageKey);
            _session = json is null ? null : JsonSerializer.Deserialize<Session>(json);
        }
        catch (JsonException)
        {
            _session = null;
        }
        _loaded = true;
        return _session;
    }

    private async Task SaveAsync(Session session)
    {
        var wasSignedIn = _session is not null;
        _session = session;
        _loaded = true;
        await js.InvokeVoidAsync("localStorage.setItem", StorageKey, JsonSerializer.Serialize(session));
        if (!wasSignedIn) NotifyAuthenticationStateChanged(GetAuthenticationStateAsync());
    }

    private sealed record TokenResponse(string AccessToken, string RefreshToken, int ExpiresIn);
}

public sealed record AuthResult(bool Succeeded, string[] Errors)
{
    public static readonly AuthResult Ok = new(true, []);
    public static AuthResult Fail(params string[] errors) => new(false, errors);
}
