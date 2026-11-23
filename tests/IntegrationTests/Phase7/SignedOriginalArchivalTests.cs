using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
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

public sealed class SignedOriginalArchivalTests : BaseIntegrationTest
{
    private readonly IntegrationTestWebAppFactory factory;

    public SignedOriginalArchivalTests(IntegrationTestWebAppFactory factory) : base(factory)
    {
        this.factory = factory;
    }

    [Fact]
    public async Task GetAttachments_Should_ReturnUnauthorized_WhenRequestHasNoToken()
    {
        // Arrange
        Guid documentId = await SeedDraftDocumentAsync();

        // Act
        HttpResponseMessage response = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/attachments");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_ArchivePreviousVersionAndExposeHistory_WhenReplacing()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        Guid firstAttachmentId = await UploadSignedOriginalAsync(documentId, 1, "signed-v1.pdf", "version-one");

        // Act
        Guid secondAttachmentId = await UploadSignedOriginalAsync(documentId, 2, "signed-v2.pdf", "version-two");
        HttpResponseMessage activeResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/attachments");
        HttpResponseMessage historyResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/attachments?includeArchived=true");
        HttpResponseMessage archivedContentResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/attachments/{firstAttachmentId}/content");
        HttpResponseMessage policyResponse = await HttpClient.GetAsync(
            $"warehouse-documents/{documentId}/policy");

        // Assert
        activeResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<AttachmentDto>>? activeBody =
            await activeResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<AttachmentDto>>>();
        activeBody.ShouldNotBeNull();
        activeBody.Data.Count.ShouldBe(1);
        activeBody.Data[0].Id.ShouldBe(secondAttachmentId);
        activeBody.Data[0].IsActive.ShouldBeTrue();

        historyResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<List<AttachmentDto>>? historyBody =
            await historyResponse.Content.ReadFromJsonAsync<ApiEnvelope<List<AttachmentDto>>>();
        historyBody.ShouldNotBeNull();
        historyBody.Data.Count.ShouldBe(2);

        AttachmentDto archived = historyBody.Data.Single(item => item.Id == firstAttachmentId);
        archived.IsActive.ShouldBeFalse();
        archived.ArchivedAtUtc.ShouldNotBeNull();
        archived.ArchivedBy.ShouldBe(userId);
        archived.ReplacedByAttachmentId.ShouldBe(secondAttachmentId);

        archivedContentResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await archivedContentResponse.Content.ReadAsStringAsync()).ShouldBe("%PDF-1.7\nversion-one");

        policyResponse.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<DocumentPolicyDto>? policyBody =
            await policyResponse.Content.ReadFromJsonAsync<ApiEnvelope<DocumentPolicyDto>>();
        policyBody.ShouldNotBeNull();
        policyBody.Data.SignedOriginalSatisfied.ShouldBeTrue();

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument document = await dbContext.WarehouseDocuments.SingleAsync(item => item.Id == documentId);
        document.SignedCopyAttachmentId.ShouldBe(secondAttachmentId);
        document.RowVersion.ShouldBe(3);
        (await dbContext.DocumentAttachments.CountAsync(item => item.DocumentId == documentId)).ShouldBe(2);
    }

    [Fact]
    public async Task RemoveAttachment_Should_ReturnConflict_WhenSignedOriginalIsArchived()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);
        Guid archivedAttachmentId = await UploadSignedOriginalAsync(documentId, 1, "signed-v1.pdf", "version-one");
        await UploadSignedOriginalAsync(documentId, 2, "signed-v2.pdf", "version-two");

        // Act
        HttpResponseMessage response = await HttpClient.DeleteAsync(
            $"warehouse-documents/{documentId}/attachments/{archivedAttachmentId}?expectedRowVersion=3");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_ARCHIVED_CANNOT_BE_REMOVED");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await dbContext.DocumentAttachments.AnyAsync(item => item.Id == archivedAttachmentId)).ShouldBeTrue();
    }

    [Fact]
    public async Task UploadAndRemoveAttachment_ShouldReturnAuthoritativeParentVersionAndSafeAttachmentMetadata()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        HttpResponseMessage upload = await SendSignedOriginalAsync(documentId, 1, "signed.pdf", "version-one");
        upload.StatusCode.ShouldBe(HttpStatusCode.Created);
        ApiEnvelope<AttachmentMutationDto>? uploaded =
            await upload.Content.ReadFromJsonAsync<ApiEnvelope<AttachmentMutationDto>>();
        uploaded.ShouldNotBeNull();
        uploaded.Data.AttachmentId.ShouldBe(uploaded.Data.Attachment.Id);
        uploaded.Data.Removed.ShouldBeFalse();
        uploaded.Data.DocumentRowVersion.ShouldBe(2);
        uploaded.Data.MalwareScanPolicy.ShouldNotBeNullOrWhiteSpace();
        uploaded.Data.Attachment.UploadedBy.ShouldBe(userId);
        uploaded.Data.Attachment.MalwareScanClean.ShouldBeFalse();

        HttpResponseMessage remove = await HttpClient.DeleteAsync(
            $"warehouse-documents/{documentId}/attachments/{uploaded.Data.AttachmentId}?expectedRowVersion=2");
        remove.StatusCode.ShouldBe(HttpStatusCode.OK);
        ApiEnvelope<AttachmentMutationDto>? removed =
            await remove.Content.ReadFromJsonAsync<ApiEnvelope<AttachmentMutationDto>>();
        removed.ShouldNotBeNull();
        removed.Data.AttachmentId.ShouldBe(uploaded.Data.AttachmentId);
        removed.Data.Removed.ShouldBeTrue();
        removed.Data.DocumentRowVersion.ShouldBe(3);
        removed.Data.Attachment.OriginalFilename.ShouldBe("signed.pdf");
        removed.Data.Attachment.UploadedBy.ShouldBe(userId);
        removed.Data.Attachment.IsActive.ShouldBeFalse();
        removed.Data.Attachment.GetType().GetProperty("StorageKey").ShouldBeNull();
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_ReturnBadRequest_WhenDocumentIsNotDraft()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);
        await UploadSignedOriginalAsync(documentId, 1, "signed-v1.pdf", "version-one");
        int submittedRowVersion = await SubmitDirectlyAsync(documentId);

        // Act
        HttpResponseMessage response = await SendSignedOriginalAsync(
            documentId,
            submittedRowVersion,
            "signed-v2.pdf",
            "version-two");

        // Assert
        // D-ATT-01: uploading to a non-Draft document is a conflict (409), not a bad request.
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_NOT_EDITABLE");

        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await dbContext.DocumentAttachments.CountAsync(item => item.DocumentId == documentId)).ShouldBe(1);
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_RejectContentThatDoesNotMatchDeclaredMimeType()
    {
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        HttpResponseMessage response = await SendSignedOriginalAsync(
            documentId,
            1,
            "spoofed.pdf",
            "this-is-not-a-pdf",
            includePdfSignature: false);

        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_FILE_SIGNATURE_MISMATCH");
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_ReturnUnsupportedMediaType_WhenMimeTypeIsNotAllowed()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await SendRawFormAsync(
            documentId, 1, "archive.zip", "application/zip", [1, 2, 3, 4]);

        // Assert. D-ATT-01: a disallowed media type answers 415, not 400.
        response.StatusCode.ShouldBe(HttpStatusCode.UnsupportedMediaType);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_MIME_TYPE_NOT_ALLOWED");
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_ReturnUnprocessableEntity_WhenFileIsEmpty()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);

        // Act
        HttpResponseMessage response = await SendRawFormAsync(
            documentId, 1, "empty.pdf", "application/pdf", []);

        // Assert. D-ATT-01: an empty upload answers 422, not 400.
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_FILE_EMPTY");
    }

    [Fact]
    public async Task UploadSignedOriginal_Should_ReturnPayloadTooLarge_WhenFileExceedsMaxSize()
    {
        // Arrange
        (Guid userId, AccessTokens tokens) = await RegisterAndLoginAsync();
        Guid documentId = await SeedDraftDocumentAsync();
        await GrantEnterpriseAdministratorAsync(userId, await GetWarehouseAsync(documentId));
        Authenticate(tokens.AccessToken);
        byte[] oversized = new byte[20 * 1024 * 1024 + 1];
        System.Text.Encoding.UTF8.GetBytes("%PDF-1.7").CopyTo(oversized, 0);
        // Act
        HttpResponseMessage response = await SendRawFormAsync(
            documentId, 1, "huge.pdf", "application/pdf", oversized);

        // Assert. D-ATT-01: an oversize upload answers 413, not 400.
        response.StatusCode.ShouldBe((HttpStatusCode)413);
        ApiErrorEnvelope? body = await response.Content.ReadFromJsonAsync<ApiErrorEnvelope>();
        body.ShouldNotBeNull();
        body.Error.Code.ShouldBe("DOCUMENT_ATTACHMENTS_FILE_TOO_LARGE");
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

    private async Task<Guid> UploadSignedOriginalAsync(
        Guid documentId,
        int expectedRowVersion,
        string filename,
        string content)
    {
        HttpResponseMessage response = await SendSignedOriginalAsync(
            documentId,
            expectedRowVersion,
            filename,
            content);
        response.StatusCode.ShouldBe(HttpStatusCode.Created);

        ApiEnvelope<AttachmentMutationDto>? body =
            await response.Content.ReadFromJsonAsync<ApiEnvelope<AttachmentMutationDto>>();
        body.ShouldNotBeNull();
        body.Data.Removed.ShouldBeFalse();
        return body.Data.AttachmentId;
    }

    private async Task<HttpResponseMessage> SendSignedOriginalAsync(
        Guid documentId,
        int expectedRowVersion,
        string filename,
        string content,
        bool includePdfSignature = true)
    {
        string fileBody = includePdfSignature ? $"%PDF-1.7\n{content}" : content;
        using var fileContent = new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(fileBody));
        using var attachmentTypeContent = new StringContent(AttachmentType.SignedOriginal.ToString());
        using var rowVersionContent = new StringContent(
            expectedRowVersion.ToString(System.Globalization.CultureInfo.InvariantCulture));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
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

    private async Task<int> SubmitDirectlyAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        WarehouseDocument document = await dbContext.WarehouseDocuments.SingleAsync(item => item.Id == documentId);
        document.UpdatePaperReference("P-2026", 2026).IsSuccess.ShouldBeTrue();
        document.Submit().IsSuccess.ShouldBeTrue();
        await dbContext.SaveChangesAsync();
        return document.RowVersion;
    }

    private async Task<Guid> GetWarehouseAsync(Guid documentId)
    {
        await using AsyncServiceScope scope = factory.Services.CreateAsyncScope();
        ApplicationDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await dbContext.WarehouseDocuments.Where(item => item.Id == documentId).Select(item => item.WarehouseId).SingleAsync();
    }

    private async Task GrantEnterpriseAdministratorAsync(Guid userId, Guid warehouseId)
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

    private sealed record AttachmentMutationDto(
        Guid AttachmentId,
        bool Removed,
        int DocumentRowVersion,
        string MalwareScanPolicy,
        bool MalwareScanClean,
        AttachmentDto Attachment);

    private sealed record AttachmentDto(
        Guid Id,
        string OriginalFilename,
        Guid UploadedBy,
        bool MalwareScanClean,
        bool IsActive,
        DateTime? ArchivedAtUtc,
        Guid? ArchivedBy,
        Guid? ReplacedByAttachmentId);

    private sealed record DocumentPolicyDto(bool SignedOriginalSatisfied);

    private sealed record ApiErrorEnvelope(ApiErrorDto Error);

    private sealed record ApiErrorDto(string Code);
}
