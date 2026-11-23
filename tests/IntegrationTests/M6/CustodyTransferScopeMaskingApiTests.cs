using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Domain.Assets;
using Domain.Common;
using Domain.Custodies;
using Domain.DocumentLines;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.Organizations;
using Domain.OrganizationalUnits;
using Domain.Permissions;
using Domain.Roles;
using Domain.Sites;
using Domain.UnitsOfMeasure;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using SharedKernel;

namespace IntegrationTests.M6;

/// <summary>
/// B11: a custody outside the caller's warehouse scope must be masked as "not found" (404 with the
/// same body as a missing custody), while a caller without the <c>custody.assign</c> permission
/// keeps getting 403 from the endpoint's permission gate.
/// </summary>
[Collection(nameof(IntegrationTestCollection))]
public sealed class CustodyTransferScopeMaskingApiTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public CustodyTransferScopeMaskingApiTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task TransferCustody_Should_ReturnNotFound_WhenTheCustodyIsOutsideTheCallersScope()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        CustodySeed custody = await SeedCustodyAsync();
        await GrantPermissionAsync(userId, WellKnownDottedPermissions.CustodyAssignId, custody.InScopeWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            $"custodies/{custody.CustodyId}/transfer",
            new
            {
                subjectType = "Asset",
                newHolderType = "Employee",
                newHolderId = Guid.NewGuid(),
                newCustodyKind = "Personal",
                expectedRowVersion = custody.RowVersion
            });

        // Assert
        string content = await response.Content.ReadAsStringAsync();
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound, content);
        ReadErrorCode(content).ShouldBe("CUSTODIES_NOT_FOUND");
    }

    [Fact]
    public async Task TransferCustody_Should_ReturnTheSameBody_ForAnOutOfScopeAndForAMissingCustody()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        CustodySeed custody = await SeedCustodyAsync();
        await GrantPermissionAsync(userId, WellKnownDottedPermissions.CustodyAssignId, custody.InScopeWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage outOfScope = await HttpClient.PostAsJsonAsync(
            $"custodies/{custody.CustodyId}/transfer",
            new
            {
                subjectType = "Asset",
                newHolderType = "Employee",
                newHolderId = Guid.NewGuid(),
                newCustodyKind = "Personal",
                expectedRowVersion = custody.RowVersion
            });
        HttpResponseMessage missing = await HttpClient.PostAsJsonAsync(
            $"custodies/{Guid.NewGuid()}/transfer",
            new
            {
                subjectType = "Asset",
                newHolderType = "Employee",
                newHolderId = Guid.NewGuid(),
                newCustodyKind = "Personal",
                expectedRowVersion = 1
            });

        // Assert
        outOfScope.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        missing.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        ReadErrorCode(await outOfScope.Content.ReadAsStringAsync())
            .ShouldBe(ReadErrorCode(await missing.Content.ReadAsStringAsync()));
    }

    [Fact]
    public async Task TransferCustody_Should_ReturnForbidden_WhenTheUserHasNoCustodyAssignPermission()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        CustodySeed custody = await SeedCustodyAsync();
        await GrantPermissionAsync(userId, WellKnownDottedPermissions.AssetViewId, custody.InScopeWarehouseId);
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await HttpClient.PostAsJsonAsync(
            $"custodies/{custody.CustodyId}/transfer",
            new
            {
                subjectType = "Asset",
                newHolderType = "Employee",
                newHolderId = Guid.NewGuid(),
                newCustodyKind = "Personal",
                expectedRowVersion = custody.RowVersion
            });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    private static string ReadErrorCode(string content)
    {
        using var body = JsonDocument.Parse(content);
        return body.RootElement.GetProperty("error").GetProperty("code").GetString()!;
    }

    private async Task GrantPermissionAsync(Guid userId, Guid permissionId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var role = Role.Create(Guid.NewGuid(), $"Custody transfer scope {Guid.NewGuid():N}", "دور اختباري", null);
        dbContext.Roles.Add(role);
        dbContext.RoleAllowedScopeTypes.Add(RoleAllowedScopeType.Create(role.Id, ScopeType.Warehouse));
        dbContext.RolePermissions.Add(RolePermission.Create(role.Id, permissionId));
        await dbContext.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        dbContext.UserRoleScopes.Add(UserRoleScope.Create(
            Guid.NewGuid(), userId, role.Id, ScopeType.Warehouse, warehouseId));
        await dbContext.SaveChangesAsync();
    }

    private async Task<CustodySeed> SeedCustodyAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..10];
        var organization = Organization.Create(Guid.NewGuid(), $"Organization {suffix}", $"O{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null);
        var organizationalUnit = OrganizationalUnit.Create(
            Guid.NewGuid(), site.Id, null, $"Operations {suffix}", $"OU-{Guid.NewGuid():N}"[..16], OrganizationalUnitType.Department);
        var inScopeWarehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Warehouse {suffix}", $"W{suffix}", "Main", true);
        var custodyWarehouse = Warehouse.Create(
            Guid.NewGuid(), site.Id, $"Other warehouse {suffix}", $"X{suffix}", "Main", true);
        var unit = UnitOfMeasure.Create(Guid.NewGuid(), $"Piece {suffix}", $"P{suffix}", "Count");
        var domain = MaterialDomain.Create(Guid.NewGuid(), $"Domain {suffix}", $"D{suffix}");
        var category = MaterialCategory.Create(Guid.NewGuid(), domain.Id, null, $"Category {suffix}", $"C{suffix}");
        var family = MaterialFamily.Create(Guid.NewGuid(), category.Id, $"Family {suffix}", $"F{suffix}");
        var material = Material.Create(
            Guid.NewGuid(), family.Id, unit.Id, $"Material {suffix}", null, $"M{suffix}", MaterialKind.Asset,
            TrackingType.Serial, false, null);
        var receiving = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), inScopeWarehouse.Id, DocumentType.Receiving, $"RC-{suffix}");
        Result<DocumentLine> line = DocumentLine.Create(
            Guid.NewGuid(), receiving.Id, material.Id, DocumentLineType.Asset, 1m, unit.Id, 1m,
            null, null, null, null);
        line.IsSuccess.ShouldBeTrue();
        Asset asset = Asset.CreateReceived(
            Guid.NewGuid(), material.Id, inScopeWarehouse.Id, line.Value.Id, $"AST{suffix}", new DateOnly(2026, 1, 1)).Value;
        // The custody is issued from the OTHER warehouse, which is outside the caller's scope.
        var issue = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), custodyWarehouse.Id, DocumentType.Issue, $"IS-{suffix}");
        Result<Custody> custody = Custody.Open(
            Guid.NewGuid(), asset.Id, PartyType.OrganizationalUnit, organizationalUnit.Id, CustodyKind.Operational,
            issue.Id, DateTime.UtcNow.AddMinutes(-5));
        custody.IsSuccess.ShouldBeTrue();
        dbContext.AddRange(organization, site, organizationalUnit);
        await dbContext.SaveChangesAsync();
        dbContext.AddRange(
            inScopeWarehouse, custodyWarehouse, unit, domain, category, family, material,
            receiving, line.Value, asset, issue, custody.Value);
        await dbContext.SaveChangesAsync();

        return new CustodySeed(custody.Value.Id, custody.Value.RowVersion, inScopeWarehouse.Id);
    }

    private sealed record CustodySeed(Guid CustodyId, int RowVersion, Guid InScopeWarehouseId);
}
