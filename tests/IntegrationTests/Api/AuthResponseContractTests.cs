using System.Text;
using System.Text.Json;
using Application.Users;
using Application.Users.GetSession;
using Domain.Common;
using Microsoft.AspNetCore.Hosting;
using Web.Api.Infrastructure;

namespace IntegrationTests.Api;

[Collection(nameof(IntegrationTestCollection))]
public sealed class AuthResponseContractTests
{
    private readonly IntegrationTestWebAppFactory factory;

    public AuthResponseContractTests(IntegrationTestWebAppFactory factory) => this.factory = factory;

    [Fact]
    public void RefreshTransport_Should_ProjectRequiredSession_AndJwtExpiration()
    {
        long expiration = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeSeconds();
        string payload = Convert.ToBase64String(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new { exp = expiration })))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        string token = $"eyJhbGciOiJub25lIn0.{payload}.signature";
        var session = new UserSessionResponse(
            new UserSessionUserDto(Guid.NewGuid(), "user@example.com", "Test", "User", null, null),
            new UserSessionRoleDto(Guid.NewGuid(), "Administrator", "مدير النظام", null),
            new UserSessionScopeDto(UserAssignmentScopeType.Enterprise, null, "Enterprise"), []);
        var transport = new RefreshTokenTransport();

        AuthenticationTokensResponse response = transport.CreateResponse(new AccessTokensResponse(token, "refresh", Guid.NewGuid(), session));

        response.Session.ShouldBeSameAs(session);
        response.ExpiresInSeconds.ShouldBeInRange(298, 300);
        response.GetType().GetProperty("RefreshToken").ShouldBeNull();
    }

    [Theory]
    [InlineData("LoginController-RequestBody", "username")]
    [InlineData("CreateUserController-RequestBody", "username")]
    [InlineData("RecoverAdministratorController-RequestBody", "username")]
    [InlineData("UpdateUserController-RequestBody", "email")]
    public async Task GeneratedSwagger_ShouldMarkRequiredLoginOrProfileFields(string requestSchemaSuffix, string requiredProperty)
    {
        using HttpClient client = factory.WithWebHostBuilder(builder => builder.UseEnvironment("Development")).CreateClient();
        using var document = JsonDocument.Parse(await client.GetStringAsync("/swagger/v1/swagger.json"));
        JsonElement schemas = document.RootElement.GetProperty("components").GetProperty("schemas");

        JsonElement request = FindSchema(schemas, requestSchemaSuffix);
        JsonElement authResponse = FindSchema(schemas, "AuthenticationTokensResponse");
        request.GetProperty("required").EnumerateArray().Select(item => item.GetString())
            .ShouldContain(requiredProperty);
        if (requestSchemaSuffix.EndsWith("UpdateUserController-RequestBody", StringComparison.Ordinal))
        {
            request.GetProperty("required").EnumerateArray().Select(item => item.GetString())
                .ShouldContain("expectedRowVersion");
        }
        authResponse.GetProperty("required").EnumerateArray().Select(item => item.GetString())
            .ShouldContain("session");
        authResponse.GetProperty("required").EnumerateArray().Select(item => item.GetString())
            .ShouldContain("expiresInSeconds");
    }

    private static JsonElement FindSchema(JsonElement schemas, string suffix) =>
        schemas.EnumerateObject()
            .First(item => item.Name.EndsWith(suffix, StringComparison.Ordinal))
            .Value;
}
