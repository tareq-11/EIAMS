using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Domain.Common;
using Domain.DocumentAttachments;
using Domain.OrganizationalUnits;
using Domain.Organizations;
using Domain.Roles;
using Domain.Sites;
using Domain.UserRoleScopes;
using Domain.WarehouseDocuments;
using Domain.Warehouses;
using Infrastructure.Database;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace IntegrationTests.Phase7;

/// <summary>
/// F-07: an attachment upload whose multipart body exceeds the request-body cap
/// (MaxFileSizeInBytes + the 64 KiB multipart overhead allowance) is rejected by the transport
/// before the application's FileTooLarge check can run. The client must still receive the
/// documented 413 DOCUMENT_ATTACHMENTS_FILE_TOO_LARGE envelope - never the English framework
/// "Failed to read the request form. Request body too large." sentence wrapped in a 400.
/// </summary>
public sealed class AttachmentRequestBodyLimitTests : BaseIntegrationTest
{
    private const long MaxFileSizeInBytes = 20L * 1024 * 1024;
    private const long MultipartOverheadBytes = 64L * 1024;

    private readonly IntegrationTestWebAppFactory factory;

    public AttachmentRequestBodyLimitTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task UploadSignedOriginal_ShouldReturnFileTooLargeEnvelope_WhenMultipartBodyExceedsRequestBodyCap()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantWarehouseEditorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        // One byte over the request-body cap so the transport rejects the body before the
        // application validator (MaxFileSizeInBytes) or the handler runs.
        byte[] oversized = new byte[MaxFileSizeInBytes + MultipartOverheadBytes + 1];
        System.Text.Encoding.UTF8.GetBytes("%PDF-1.7").CopyTo(oversized, 0);

        // Act
        HttpResponseMessage response = await SendRawFormAsync(documentId, 1, "huge.pdf", "application/pdf", oversized);
        string raw = await response.Content.ReadAsStringAsync();

        // Assert. D-ATT-01 / F-07: the oversize body answers the same 413 envelope as the in-app
        // validator, and the framework's English sentence never reaches the client.
        response.StatusCode.ShouldBe((HttpStatusCode)413, $"RAW BODY: {raw}");
        raw.ShouldNotContain("Failed to read the request form", Case.Insensitive);
        raw.ShouldNotContain("Request body too large", Case.Insensitive);

        using var document = JsonDocument.Parse(raw);
        JsonElement error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("DOCUMENT_ATTACHMENTS_FILE_TOO_LARGE");
        error.GetProperty("details").GetProperty("max_size_in_bytes").GetInt64().ShouldBe(MaxFileSizeInBytes);
    }

    [Fact]
    public async Task UploadSignedOriginal_ShouldKeepBadRequestEnvelope_WhenFormValueIsMalformed()
    {
        // Arrange - regression guard: a genuinely malformed request (AttachmentType value that
        // maps to no enum member) must still render the normal validation 400, never the 413
        // body-too-large envelope.
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantWarehouseEditorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        byte[] bytes = System.Text.Encoding.UTF8.GetBytes("%PDF-1.7");
        using var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        using var attachmentTypeContent = new StringContent("NotAnAttachmentType");
        using var rowVersionContent = new StringContent("1");
        using var malformedForm = new MultipartFormDataContent
        {
            { fileContent, "File", "small.pdf" },
            { attachmentTypeContent, "AttachmentType" },
            { rowVersionContent, "ExpectedRowVersion" }
        };

        // Act
        HttpResponseMessage response = await HttpClient.PostAsync(
            $"warehouse-documents/{documentId}/attachments",
            malformedForm);
        string raw = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest, $"RAW BODY: {raw}");
        raw.ShouldNotContain("Request body too large", Case.Insensitive);
        raw.ShouldNotContain("Multipart body length limit", Case.Insensitive);
        using var payload = JsonDocument.Parse(raw);
        payload.RootElement.GetProperty("error").GetProperty("code").GetString()
            .ShouldBe("REQUEST_VALIDATION_FAILED");
    }

    [Fact]
    public async Task UploadSignedOriginal_ShouldReachApplicationValidator_WhenBodySitsJustUnderTheCap()
    {
        // Arrange - regression guard: a body that fits under the request-body cap but whose file
        // exceeds MaxFileSizeInBytes must still reach the application validator and answer the
        // same 413 envelope; the transport must not reject it first.
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantWarehouseEditorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        byte[] tooLargeForValidator = new byte[MaxFileSizeInBytes + 4096];
        System.Text.Encoding.UTF8.GetBytes("%PDF-1.7").CopyTo(tooLargeForValidator, 0);

        // Act
        HttpResponseMessage response = await SendRawFormAsync(
            documentId, 1, "huge.pdf", "application/pdf", tooLargeForValidator);
        string raw = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe((HttpStatusCode)413, $"RAW BODY: {raw}");
        raw.ShouldNotContain("Failed to read the request form", Case.Insensitive);
        using var document = JsonDocument.Parse(raw);
        JsonElement error = document.RootElement.GetProperty("error");
        error.GetProperty("code").GetString().ShouldBe("DOCUMENT_ATTACHMENTS_FILE_TOO_LARGE");
        error.GetProperty("details").GetProperty("max_size_in_bytes").GetInt64().ShouldBe(MaxFileSizeInBytes);
    }

    private async Task<HttpResponseMessage> SendRawFormAsync(
        Guid documentId,
        int expectedRowVersion,
        string filename,
        string contentType,
        byte[] bytes)
    {
        using var fileContent = new ByteArrayContent(bytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        using var attachmentTypeContent = new StringContent(AttachmentType.SignedOriginal.ToString());
        using var rowVersionContent = new StringContent(
            expectedRowVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var form = new MultipartFormDataContent
        {
            { fileContent, "File", filename },
            { attachmentTypeContent, "AttachmentType" },
            { rowVersionContent, "ExpectedRowVersion" }
        };

        return await HttpClient.PostAsync(
            $"warehouse-documents/{documentId}/attachments",
            form);
    }

    private async Task<Guid> SeedDraftDocumentAsync()
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        string suffix = Guid.NewGuid().ToString("N")[..12];
        var organization = Organization.Create(Guid.NewGuid(), $"Organization {suffix}", $"ORG{suffix}");
        var site = Site.Create(Guid.NewGuid(), organization.Id, $"Site {suffix}", $"S{suffix}", null);
        var organizationalUnit = OrganizationalUnit.Create(
            Guid.NewGuid(), site.Id, null, $"Directorate {suffix}", $"OU-{Guid.NewGuid():N}"[..16], OrganizationalUnitType.Directorate);
        var warehouse = Warehouse.Create(
            Guid.NewGuid(),
            site.Id,
            $"Warehouse {suffix}",
            $"W{suffix}",
            "General",
            true,
            organizationalUnit.Id);
        var document = WarehouseDocument.CreateDraft(
            Guid.NewGuid(), warehouse.Id, DocumentType.Receiving, $"REC-{suffix}");
        dbContext.AddRange(organization, site, organizationalUnit, warehouse, document);
        await dbContext.SaveChangesAsync();
        return document.Id;
    }

    private async Task<Guid> GetWarehouseAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await dbContext.WarehouseDocuments
            .Where(item => item.Id == documentId)
            .Select(item => item.WarehouseId)
            .SingleAsync();
    }

    private async Task GrantWarehouseEditorAsync(Guid userId, Guid warehouseId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleId = Guid.NewGuid();
        dbContext.Roles.Add(Domain.Roles.Role.Create(roleId, $"Attachment editor {roleId:N}", "دور اختباري", null));
        dbContext.RoleAllowedScopeTypes.Add(Domain.Roles.RoleAllowedScopeType.Create(roleId, ScopeType.Warehouse));
        dbContext.RolePermissions.AddRange(
            Domain.Roles.RolePermission.Create(roleId, Domain.Permissions.WellKnownDottedPermissions.DocumentViewId),
            Domain.Roles.RolePermission.Create(roleId, Domain.Permissions.WellKnownDottedPermissions.DocumentCreateId),
            Domain.Roles.RolePermission.Create(roleId, Domain.Permissions.WellKnownDottedPermissions.DocumentUpdateId));
        await dbContext.UserRoleScopes.Where(item => item.UserId == userId).ExecuteDeleteAsync();
        dbContext.UserRoleScopes.Add(UserRoleScope.Create(Guid.NewGuid(), userId, roleId, ScopeType.Warehouse, warehouseId));
        await dbContext.SaveChangesAsync();
    }
}
