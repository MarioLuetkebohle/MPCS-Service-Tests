namespace MpcsTestService.Infrastructure;

public sealed class MongoOptions
{
    public string ConnectionString { get; set; } = "";
}

public sealed class TargetOptions
{
    public string[] AllowedOrigins { get; set; } = [];
}

/// <summary>Optional Keycloak password grant for the verification GET. Url is the realm URL.</summary>
public sealed class KeycloakOptions
{
    public string Url { get; set; } = "";
    public string ClientId { get; set; } = "";
    public string Username { get; set; } = "";
    public string Password { get; set; } = "";

    public bool Enabled => !string.IsNullOrWhiteSpace(Url);

    public bool IsValid =>
        new[] { Url, ClientId, Username, Password }.All(string.IsNullOrWhiteSpace) ||
        (Uri.TryCreate(Url, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https" &&
         string.IsNullOrEmpty(uri.UserInfo) && new[] { ClientId, Username, Password }.All(value => !string.IsNullOrWhiteSpace(value)));

    public Uri TokenEndpoint => new($"{Url.TrimEnd('/')}/protocol/openid-connect/token");
}
