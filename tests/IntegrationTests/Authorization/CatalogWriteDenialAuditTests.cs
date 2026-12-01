using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Abstractions.Authorization;
using Domain.AuditLogs;
using Domain.Common;
using Domain.Roles;
using Domain.UserRoleScopes;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Authorization;

[Collection(nameof(IntegrationTestCollection))]
public sealed class CatalogWriteDenialAuditTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CatalogWriteDenialAuditTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task AuthenticatedCatalogWriteForbid_IsAuditedOnceWithoutRequestBody_WhileOtherResultsAreNot()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignCatalogPermissionsAsync(userId, canWrite: false);
        Authenticate(tokens.AccessToken);
        const string bodySentinel = "never-store-this-request-body-value";

        HttpResponseMessage write = await HttpClient.PostAsJsonAsync(
            "catalog/materials",
            new { nameAr = "مادة", nameEn = bodySentinel, code = "X-1" });
        write.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await write.Content.ReadAsStringAsync());

        await using (AsyncServiceScope scope = factory.Services.CreateAsyncScope())
        {
            ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            List<AuditLog> auditRows = await context.AuditLogs.AsNoTracking()
                .Where(item => item.UserId == userId && item.Action == AuditActions.AccessDenied)
                .ToListAsync();
            auditRows.Count.ShouldBe(1);
            AuditLog audit = auditRows[0];
            audit.EntityType.ShouldBe("User");
            audit.EntityId.ShouldBe(userId);
            audit.CommandName.ShouldBe("CatalogWriteAuthorization");
            audit.RequestId.ShouldNotBeNullOrWhiteSpace();
            audit.Summary.ShouldNotBeNull();
            audit.Summary.ShouldNotContain(bodySentinel);
            using var summary = JsonDocument.Parse(audit.Summary);
            summary.RootElement.GetProperty("event").GetString().ShouldBe("catalog.write.authorization_denied");
            summary.RootElement.GetProperty("permission").GetString().ShouldBe(PermissionCodes.Catalog.Manage);
            summary.RootElement.GetProperty("decision").GetString().ShouldBe("forbidden");
        }

        HttpResponseMessage catalogRead = await HttpClient.GetAsync("catalog/materials?Page=1&PageSize=1");
        catalogRead.StatusCode.ShouldBe(HttpStatusCode.OK, await catalogRead.Content.ReadAsStringAsync());
        HttpResponseMessage nonCatalogDenied = await HttpClient.GetAsync("warehouses?Page=1&PageSize=1");
        nonCatalogDenied.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await nonCatalogDenied.Content.ReadAsStringAsync());

        HttpClient.DefaultRequestHeaders.Authorization = null;
        HttpResponseMessage anonymousChallenge = await HttpClient.PostAsJsonAsync("catalog/materials", new { });
        anonymousChallenge.StatusCode.ShouldBe(HttpStatusCode.Unauthorized, await anonymousChallenge.Content.ReadAsStringAsync());

        await using AsyncServiceScope finalScope = factory.Services.CreateAsyncScope();
        ApplicationDbContext finalContext = finalScope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await finalContext.AuditLogs.CountAsync(item =>
            item.UserId == userId && item.Action == AuditActions.AccessDenied)).ShouldBe(1);
    }

    [Fact]
    public async Task AuthorizedCatalogWriteValidationFailure_DoesNotCreateDenialAudit()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        await AssignCatalogPermissionsAsync(userId, canWrite: true);
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await HttpClient.PostAsJsonAsync("catalog/materials", new { });

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await context.AuditLogs.CountAsync(item =>
            item.UserId == userId && item.Action == AuditActions.AccessDenied)).ShouldBe(0);
    }

    private async Task AssignCatalogPermissionsAsync(Guid userId, bool canWrite)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        var role = Role.Create(roleId, $"catalog-audit-{roleId:N}", "دور تدقيق", null);
        context.Roles.Add(role);
        context.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(roleId, ScopeType.Enterprise));
        Guid viewPermissionId = await context.Permissions.Where(item => item.Code == PermissionCodes.Catalog.View)
            .Select(item => item.Id).SingleAsync();
        context.RolePermissions.Add(RolePermission.Create(roleId, viewPermissionId));
        if (canWrite)
        {
            Guid managePermissionId = await context.Permissions.Where(item => item.Code == PermissionCodes.Catalog.Manage)
                .Select(item => item.Id).SingleAsync();
            context.RolePermissions.Add(RolePermission.Create(roleId, managePermissionId));
        }

        context.UserRoleScopes.RemoveRange(context.UserRoleScopes.Where(item => item.UserId == userId));
        context.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, roleId, ScopeType.Enterprise, scopeId: null));
        await context.SaveChangesAsync();
    }
}
