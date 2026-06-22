using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using FubarDev.FtpServer;
using FubarDev.FtpServer.AccountManagement;

namespace LiveImageDisplay.Services.Ftp;

/// <summary>
/// Validates the single camera login against the username/password from
/// settings. There is exactly one account; anything else is rejected.
/// </summary>
public sealed class CustomMembershipProvider : IMembershipProvider
{
    private readonly string _username;
    private readonly string _password;

    public CustomMembershipProvider(string username, string password)
    {
        _username = username;
        _password = password;
    }

    public Task<MemberValidationResult> ValidateUserAsync(string username, string password)
    {
        var ok = string.Equals(username, _username, StringComparison.Ordinal)
                 && string.Equals(password, _password, StringComparison.Ordinal);

        if (!ok)
            return Task.FromResult(new MemberValidationResult(MemberValidationStatus.InvalidLogin));

        // Build an authenticated principal. The authentication type ("ftp")
        // must be non-null for ClaimsIdentity.IsAuthenticated to be true.
        var identity = new ClaimsIdentity("ftp");
        identity.AddClaim(new Claim(ClaimsIdentity.DefaultNameClaimType, username));
        var principal = new ClaimsPrincipal(identity);

        return Task.FromResult(
            new MemberValidationResult(MemberValidationStatus.AuthenticatedUser, principal));
    }
}
