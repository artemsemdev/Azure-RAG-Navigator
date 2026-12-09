namespace RAGNavigator.Web.Configuration;

public sealed record EndpointAuthOptions(
    string Mode,
    string? Authority,
    string? Audience,
    IReadOnlyList<string> AdminRoles,
    string? ClientSecret)
{
    public bool UseOidc => string.Equals(Mode, "Oidc", StringComparison.OrdinalIgnoreCase);
    public bool UseEntra => string.Equals(Mode, "Entra", StringComparison.OrdinalIgnoreCase);
    public bool UseIdentity => UseOidc || UseEntra || string.Equals(Mode, "Bearer", StringComparison.OrdinalIgnoreCase);
}
