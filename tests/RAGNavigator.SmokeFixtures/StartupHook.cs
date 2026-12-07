// The .NET host loads the fixture assembly before ASP.NET Core discovers
// its IHostingStartup. Only the Aspire integration test sets this startup hook.
internal static class StartupHook
{
    public static void Initialize() { }
}
