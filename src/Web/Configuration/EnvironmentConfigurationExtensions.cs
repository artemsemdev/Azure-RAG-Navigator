namespace RAGNavigator.Web.Configuration;

public static class EnvironmentConfigurationExtensions
{
    public static void AddMappedEnvironmentVariables(this ConfigurationManager config)
    {
        var envMappings = new Dictionary<string, string>
        {
            ["AUTH_MODE"] = "Security:AuthMode",
            ["JWT_AUTHORITY"] = "Security:Jwt:Authority",
            ["JWT_AUDIENCE"] = "Security:Jwt:Audience",
            ["APPLICATIONINSIGHTS_CONNECTION_STRING"] = "Observability:ApplicationInsightsConnectionString"
        };

        foreach (var (envVar, configKey) in envMappings)
        {
            var value = Environment.GetEnvironmentVariable(envVar);
            if (!string.IsNullOrEmpty(value))
                config[configKey] = value;
        }
    }
}
