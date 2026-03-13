using Microsoft.AspNetCore.Components.Server.ProtectedBrowserStorage;

namespace EvaluatiesConnector.Presentation.AdminPortal.Services;

public class AuthenticationService
{
    private readonly ProtectedSessionStorage _sessionStorage;
    private readonly IConfiguration _configuration;
    private const string AuthKey = "authenticated";

    public AuthenticationService(
        ProtectedSessionStorage sessionStorage,
        IConfiguration configuration)
    {
        _sessionStorage = sessionStorage;
        _configuration = configuration;
    }

    public bool IsAuthenticationEnabled => _configuration.GetValue<bool>("Authentication:Portal:Enabled");

    public async Task<bool> IsAuthenticatedAsync()
    {
        if (!IsAuthenticationEnabled) return true;
        
        try
        {
            var result = await _sessionStorage.GetAsync<bool>(AuthKey);
            return result.Success && result.Value;
        }
        catch
        {
            return false;
        }
    }

    public async Task<bool> LoginAsync(string username, string password)
    {
        var configUsername = _configuration["Authentication:Portal:Username"];
        var configPassword = _configuration["Authentication:Portal:Password"];

        Console.WriteLine($"Login attempt - Username: '{username}', Config Username: '{configUsername}'");
        Console.WriteLine($"Login attempt - Password: '{password}', Config Password: '{configPassword}'");
        Console.WriteLine($"Match: {username == configUsername && password == configPassword}");

        if (username == configUsername && password == configPassword)
        {
            await _sessionStorage.SetAsync(AuthKey, true);
            return true;
        }

        return false;
    }

    public async Task LogoutAsync()
    {
        await _sessionStorage.DeleteAsync(AuthKey);
    }
}
