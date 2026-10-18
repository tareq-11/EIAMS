using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Common;
using Domain.Organizations;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.M4;

/// <summary>
/// The bare create route (<c>POST /warehouse-documents</c>) must not accept
/// <see cref="DocumentType.Opening"/>: an Opening created here carries no lines, so it
/// could never establish a balance, and every legitimate Opening is created through the
/// complete-draft endpoint which requires its opening as-of date. Before the guard the
/// request died with the raw <c>ck_warehouse_documents_opening_as_of_date_required</c>
/// CHECK constraint as an HTTP 500; it must now answer a 400 domain error.
/// </summary>
public sealed class CreateWarehouseDocumentOpeningTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CreateWarehouseDocumentOpeningTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task BareCreate_ShouldAnswerTheDomainValidationErrorInsteadOfAServerFailure_WhenDocumentTypeIsOpening()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId,
            documentType = "Opening"
        });

        // The defect this guards against: an Npgsql 23514 CHECK-constraint failure
        // answering 500 SERVER_FAILURE. The type rule is a request contract, so it
        // must answer the domain error, never a server failure.
        string rawBody = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, rawBody);
        rawBody.ShouldNotContain("SERVER_FAILURE");

        using var body = JsonDocument.Parse(rawBody);
        JsonElement error = body.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("VALIDATION_GENERAL");
        error.GetProperty("details").GetProperty("errors")[0].GetProperty("code").GetString()
            .ShouldBe(WarehouseDocumentErrors.BareCreateUnsupportedType(DocumentType.Opening).Code);

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == warehouseId &&
            document.DocumentType == DocumentType.Opening)).ShouldBe(0);
    }

    [Fact]
    public async Task BareCreate_ShouldStillCreateANonOpeningDraft()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid warehouseId = await SeedWarehouseAsync();
        await GrantDocumentCreateAsync(userId, warehouseId);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("warehouse-documents", new
        {
            warehouseId,
            documentType = "Receiving"
        });

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.WarehouseDocuments.CountAsync(document =>
            document.WarehouseId == warehouseId &&
            document.DocumentType == DocumentType.Receiving)).ShouldBe(1);
    }

    private async Task GrantDocumentCreateAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        context.Roles.Add(Role.Create(roleId, $"Bare create role {roleId:N}", "دور اختباري", null));
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        context.RolePermissions.Add(RolePermission.Create(roleId, WellKnownDottedPermissions.DocumentCreateId));
        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await context.SaveChangesAsync();
    }

    private async Task<Guid> SeedWarehouseAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Bare create org {suffix}", $"BO{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Bare create site {suffix}", $"BS{suffix}", null);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Bare create warehouse {suffix}", $"BW{suffix}", "Test", true);
        context.AddRange(organization, site, warehouse);
        await context.SaveChangesAsync();
        return warehouse.Id;
    }
}
