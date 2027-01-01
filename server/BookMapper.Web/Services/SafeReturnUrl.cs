namespace BookMapper.Web.Services;

public static class SafeReturnUrl
{
    /// <summary>Only paths inside this app are allowed after sign-in, so a crafted link
    /// (login?returnUrl=https://evil.example or //evil.example) can't send someone to another site.
    /// Browsers treat "\" like "/", so backslashes are rejected too.</summary>
    public static string Resolve(string? returnUrl)
    {
        if (string.IsNullOrWhiteSpace(returnUrl)) return "library";
        var path = returnUrl.Trim();
        if (path.Contains(':') || path.Contains('\\') || path.StartsWith("//")) return "library";
        path = path.TrimStart('/');
        return path.StartsWith("login") || path.StartsWith("register") ? "library" : path;
    }
}
