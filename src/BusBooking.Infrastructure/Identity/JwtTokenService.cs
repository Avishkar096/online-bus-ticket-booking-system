using BusBooking.Application.Identity;
using Microsoft.Extensions.Configuration;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;

namespace BusBooking.Infrastructure.Identity;

internal sealed class JwtTokenService : IJwtTokenService
{
    private readonly SymmetricSecurityKey _signingKey;  // "SigningKey": "VerySecretKey123456789..."
    private readonly string _issuer;                  // Represents who created the token.
    private readonly string _audience;            // Represents who is allowed to use the token.      

    public int AccessTokenExpiryMinutes { get; }      // token lifetime

    public JwtTokenService(IConfiguration config)
    {
        var section    = config.GetSection("LocalJwt"); //reads from appsettings.json for local JWT configuration.
        var signingKey = section["SigningKey"]
            ?? throw new InvalidOperationException("LocalJwt:SigningKey is not configured.");      // If the signing key is missing the application immediately throws an exception.

        _signingKey          = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey));  //JWT signing requires bytes so covert the string to a byte array using UTF-8 encoding.
        _issuer              = section["Issuer"]   ?? "https://api.busbooking.com";
        _audience            = section["Audience"] ?? "https://api.busbooking.com";
        AccessTokenExpiryMinutes = int.TryParse(section["AccessTokenExpiryMinutes"], out var m) ? m : 30;  // Default to 30 minutes if not configured or invalid.
    }

    public string IssueAccessToken(Guid appUserId, string email, string displayName, IEnumerable<string> roles) // This method creates a JWT.
    {
        var claims = new List<Claim>
        {
            // Embed app:userId so AppClaimsTransformer finds it and short-circuits
            new("app:userId",                      appUserId.ToString()),        // application's custom claim.
            new(JwtRegisteredClaimNames.Sub,       appUserId.ToString()),         // Who owns this token gets userid 
            new(JwtRegisteredClaimNames.Email,     email),
            new("name",                            displayName),
            new(JwtRegisteredClaimNames.Jti,       Guid.NewGuid().ToString()),     // jti = jwt id , Every token gets a unique ID.
        };

        foreach (var role in roles)
            claims.Add(new Claim("roles", role));

        var descriptor = new SecurityTokenDescriptor      // Build a token with these properties
        {
            Subject            = new ClaimsIdentity(claims),
            Issuer             = _issuer,
            Audience           = _audience,
            Expires            = DateTime.UtcNow.AddMinutes(AccessTokenExpiryMinutes),
            SigningCredentials = new SigningCredentials(_signingKey, SecurityAlgorithms.HmacSha256), // This digitally signs the JWT. Algorithm used is HMAC-SHA256, which is a widely accepted and secure choice for signing JWTs.
        };

        var handler = new JwtSecurityTokenHandler();            // Microsoft's class that creates JWTs.
        return handler.WriteToken(handler.CreateToken(descriptor)); // Converts the token into a compact string.
    }
}
