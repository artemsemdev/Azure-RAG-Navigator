using Microsoft.Identity.Web;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authentication.JwtBearer;

namespace RAGNavigator.Web.Configuration;

public static class EndpointAuthExtensions
{
    public static EndpointAuthOptions BindEndpointAuthOptions(this IConfiguration configuration)
    {
        var mode = configuration.GetValue("Security:AuthMode", "ApiKey");
        if (!string.Equals(mode, "ApiKey", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mode, "Bearer", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mode, "Oidc", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(mode, "Entra", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Security:AuthMode must be 'ApiKey', 'Bearer', 'Oidc', or 'Entra'.");
        }

        var options = new EndpointAuthOptions(
            Mode: mode,
            Authority: configuration.GetValue<string>("Security:Jwt:Authority"),
            Audience: configuration.GetValue<string>("Security:Jwt:Audience"),
            AdminRoles: configuration.GetSection("Security:Jwt:AdminRoles").Get<string[]>() ?? ["RAGNavigator.Admin"],
            ClientSecret: configuration["Security:Oidc:ClientSecret"]);

        if (options.UseIdentity && !options.UseEntra &&
            (string.IsNullOrWhiteSpace(options.Authority) || string.IsNullOrWhiteSpace(options.Audience)))
        {
            throw new InvalidOperationException(
                "Security:Jwt:Authority and Security:Jwt:Audience are required for identity authentication.");
        }

        return options;
    }

    public static IServiceCollection AddEndpointAuthentication(
        this IServiceCollection services,
        EndpointAuthOptions options,
        IWebHostEnvironment environment, IConfiguration configuration)
    {
        if (!options.UseIdentity)
            return services;

        if (options.UseOidc)
        {
            if (!Uri.TryCreate(options.Authority, UriKind.Absolute, out var authority) ||
                authority.Scheme != "https" && !(environment.IsDevelopment() && authority.IsLoopback && authority.Scheme == "http"))
                throw new InvalidOperationException("OIDC authority must be HTTPS or a loopback HTTP address in Development.");

            services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
                .AddCookie(cookie =>
                {
                    cookie.LoginPath = "/signin";
                    cookie.Cookie.HttpOnly = true;
                    cookie.Cookie.SameSite = SameSiteMode.Lax;
                    cookie.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    cookie.ExpireTimeSpan = TimeSpan.FromHours(2);
                    cookie.SlidingExpiration = false;
                    cookie.Events.OnRedirectToLogin = context =>
                    {
                        if (context.Request.Path.StartsWithSegments("/api"))
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        else
                            context.Response.Redirect(context.RedirectUri);
                        return Task.CompletedTask;
                    };
                })
                .AddOpenIdConnect(oidc =>
                {
                    oidc.Authority = options.Authority;
                    oidc.ClientId = options.Audience!;
                    oidc.ClientSecret = options.ClientSecret;
                    oidc.ResponseType = "code";
                    oidc.UsePkce = true;
                    oidc.SaveTokens = false;
                    oidc.RequireHttpsMetadata = authority.Scheme == "https";
                    oidc.MapInboundClaims = false;
                    oidc.TokenValidationParameters.RoleClaimType = "roles";
                    oidc.TokenValidationParameters.NameClaimType = "preferred_username";
                });
        }
        else if (options.UseEntra)
        {
            var entra = configuration.GetRequiredSection("AzureAd");
            if (!Guid.TryParse(entra["TenantId"], out _) || !Guid.TryParse(entra["ClientId"], out _))
                throw new InvalidOperationException("AzureAd:TenantId and AzureAd:ClientId must identify the target tenant and application.");
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddMicrosoftIdentityWebApi(entra);
        }
        else
        {
            services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
                .AddJwtBearer(jwt =>
                {
                    jwt.Authority = options.Authority;
                    jwt.Audience = options.Audience;
                    jwt.RequireHttpsMetadata = !environment.IsDevelopment();
                });
        }

        services.AddAuthorization(auth =>
        {
            auth.AddPolicy("chat-user", policy =>
            {
                policy.RequireAuthenticatedUser();
                if (options.UseOidc || options.UseEntra)
                    policy.RequireRole(["Reader", "SecurityReader", "Admin"]);
            });
            auth.AddPolicy("reindex-admin", policy =>
            {
                policy.RequireAuthenticatedUser();
                policy.RequireRole(options.AdminRoles);
            });
        });

        return services;
    }
}
