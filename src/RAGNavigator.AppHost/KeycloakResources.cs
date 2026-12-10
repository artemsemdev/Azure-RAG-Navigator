using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Dotnet;
using Microsoft.Extensions.Configuration;

namespace RAGNavigator.AppHost;

internal static class KeycloakResources
{
    internal static string? ConnectIdentity(this IDistributedApplicationBuilder app, IResourceBuilder<DotnetProjectResource> web)
    {
        if (app.Configuration["OIDC_AUTHORITY"] is { Length: > 0 } externalAuthority)
        {
            if (app.Configuration["Parameters:oidc-client-secret"] is { Length: > 0 })
                web.WithEnvironment("Security__Oidc__ClientSecret", app.AddParameter("oidc-client-secret", secret: true));
            return externalAuthority;
        }

        if (!app.Configuration.GetValue("Features:Identity", string.IsNullOrEmpty(app.Configuration["Parameters:local-admin-key"])))
            return null;

        var keycloakPort = app.Configuration.GetValue("Keycloak:Port", 8180);
        var webPort = app.Configuration.GetValue("Keycloak:WebPort", 5080);
        var authorityHost = FormattableString.Invariant($"http://127.0.0.1:{keycloakPort}");
        var webHost = FormattableString.Invariant($"http://127.0.0.1:{webPort}");
        var secret = Secret(app, "web-client");
        var keycloak = app.AddContainer("keycloak", "keycloak/keycloak", "26.8.2")
            .WithImageRegistry("quay.io")
            .WithImageSHA256("b12c63c23040beff917078db3d32acfefae21383dc96362cd4b47dd7a9e3ec43")
            .WithArgs("start-dev", "--import-realm")
            .WithEnvironment("KC_HOSTNAME", authorityHost)
            .WithEnvironment("RAGNAV_WEB_ORIGIN", webHost)
            .WithEnvironment("RAGNAV_WEB_SECRET", secret)
            .WithEnvironment("RAGNAV_READER_PASSWORD", Secret(app, "reader"))
            .WithEnvironment("RAGNAV_SECURITY_READER_PASSWORD", Secret(app, "security-reader"))
            .WithEnvironment("RAGNAV_ADMIN_PASSWORD", Secret(app, "admin"))
            .WithBindMount(app.Configuration["Keycloak:RealmDirectory"] ?? "keycloak", "/opt/keycloak/data/import", isReadOnly: true)
            .WithHttpEndpoint(port: keycloakPort, targetPort: 8080, name: "http", isProxied: false)
            .WithEndpoint("http", endpoint => endpoint.TargetHost = "127.0.0.1")
            .WithHttpHealthCheck("/realms/ragnav/.well-known/openid-configuration");

        web.WithEndpoint("http", endpoint => endpoint.Port = webPort)
            .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
            .WithEnvironment("Security__Oidc__ClientSecret", secret)
            .WaitForStart(keycloak);
        return authorityHost + "/realms/ragnav";
    }

    private static IResourceBuilder<ParameterResource> Secret(IDistributedApplicationBuilder app, string id) =>
        app.AddParameter($"keycloak-{id}", new GenerateParameterDefault { MinLength = 32, Special = false },
            secret: true, persist: true);
}
