using System.IdentityModel.Tokens.Jwt;
using FSCM.Application.Features.Identity;
using FSCM.Domain.Entities;
using FSCM.Infrastructure.Identity;
using Microsoft.Extensions.Configuration;

namespace FSCM.UnitTests.Identity;

[Trait("ProductionMethod", "JwtIdentityTokenProvider.ctor(IConfiguration configuration)")]
public sealed class JwtProviderConfigurationTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact, Trait("CaseId", "JWT-CONFIG-01"), Trait("Classification", "N")]
    public void Optional_lifetimes_and_algorithm_use_the_documented_defaults() => Observe(Settings(), 60, 30);

    [Fact, Trait("CaseId", "JWT-CONFIG-02"), Trait("Classification", "N")]
    public void Explicit_positive_access_and_refresh_lifetimes_are_retained()
    {
        var values = Settings();
        values["Jwt:Algorithm"] = "HS256";
        values["Jwt:AccessTokenExpiryMinutes"] = "10";
        values["Jwt:RefreshTokenExpiryDays"] = "7";
        Observe(values, 10, 7);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("JWT-CONFIG-03", "Jwt:Issuer", "Jwt:Issuer must be configured.")]
    [InlineData("JWT-CONFIG-04", "Jwt:Audience", "Jwt:Audience must be configured.")]
    [InlineData("JWT-CONFIG-05", "Jwt:Secret", "Jwt:Secret must be configured.")]
    public void Required_configuration_cannot_be_omitted(string id, string key, string message)
    {
        Assert.StartsWith("JWT-CONFIG-", id);
        var values = Settings();
        values.Remove(key);
        Reject(values, message);
    }

    [Fact, Trait("CaseId", "JWT-CONFIG-06"), Trait("Classification", "A")]
    public void An_unsupported_signing_algorithm_is_rejected()
    {
        var values = Settings();
        values["Jwt:Algorithm"] = "RS256";
        Reject(values, "Jwt:Algorithm must be HS256, HS384, or HS512.");
    }

    [Fact, Trait("CaseId", "JWT-CONFIG-07"), Trait("Classification", "A")]
    public void Zero_access_lifetime_is_rejected()
    {
        var values = Settings();
        values["Jwt:AccessTokenExpiryMinutes"] = "0";
        Reject(values, "Jwt:AccessTokenExpiryMinutes must be greater than zero.");
    }

    [Fact, Trait("CaseId", "JWT-CONFIG-08"), Trait("Classification", "A")]
    public void Zero_refresh_lifetime_is_rejected()
    {
        var values = Settings();
        values["Jwt:RefreshTokenExpiryDays"] = "0";
        Reject(values, "Jwt:RefreshTokenExpiryDays must be greater than zero.");
    }

    [Fact, Trait("CaseId", "JWT-CONFIG-09"), Trait("Classification", "B")]
    public void Thirty_one_UTF8_bytes_are_below_the_key_configuration_minimum()
    {
        var values = Settings();
        values["Jwt:Secret"] = new string('x', 31);
        Reject(values, "Jwt:Secret must contain at least 32 UTF-8 bytes.");
    }

    [Fact, Trait("CaseId", "JWT-CONFIG-10"), Trait("Classification", "B")]
    public void Exactly_thirty_two_UTF8_bytes_are_accepted_even_with_fewer_characters()
    {
        var values = Settings();
        values["Jwt:Secret"] = new string('é', 16);
        Observe(values, 60, 30);
    }

    private static Dictionary<string, string?> Settings() => new()
    {
        ["Jwt:Issuer"] = "unit-issuer", ["Jwt:Audience"] = "unit-audience",
        ["Jwt:Secret"] = new string('x', 32) // Synthetic fixture only; no local settings are read.
    };

    private static void Reject(Dictionary<string, string?> values, string message) => Assert.Equal(message,
        Assert.Throws<InvalidOperationException>(() => new JwtIdentityTokenProvider(Configuration(values))).Message);

    private static void Observe(Dictionary<string, string?> values, int accessMinutes, int refreshDays)
    {
        var provider = new JwtIdentityTokenProvider(Configuration(values));
        Assert.Equal(TimeSpan.FromDays(refreshDays), provider.RefreshTokenLifetime);
        var issued = provider.CreateAccessToken(new UserAccount
        {
            Id = Guid.Parse("11111111-1111-1111-1111-111111111111"), Email = "unit@example.test", FullName = "Unit User", Role = "Admin", IsActive = true
        }, IdentityScope.Empty, Now);
        Assert.Equal(Now.AddMinutes(accessMinutes), issued.ExpiresAt);
        var token = new JwtSecurityTokenHandler().ReadJwtToken(issued.Token);
        Assert.Equal("unit-issuer", token.Issuer);
        Assert.Equal(new[] { "unit-audience" }, token.Audiences);
        Assert.Equal("HS256", token.Header.Alg);
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) => new ConfigurationBuilder().AddInMemoryCollection(values).Build();
}
