using Domain.Custodies;
using Domain.Users;
using Domain.WarehouseDocuments;
using Microsoft.AspNetCore.Http;
using SharedKernel;
using Web.Api.Infrastructure;

namespace Application.UnitTests.ErrorCodes;

/// <summary>
/// Pins the error-code normalization rule that every domain error code on the wire depends on.
/// </summary>
/// <remarks>
/// WHY THIS TEST EXISTS. <c>ApiResults.CreateErrorResponse</c> normalizes every domain error
/// code before it reaches the wire, so the dotted PascalCase literal written in C# (for example
/// <c>Users.NotFound</c>) is always emitted as UPPER_SNAKE (<c>USERS_NOT_FOUND</c>). The
/// frontend's Arabic error-copy table is keyed exclusively on the UPPER_SNAKE form, so a silent
/// change to this rule would break every Arabic error message on the client while no test on
/// either side failed.
///
/// THE RULE, AS IMPLEMENTED. Every character that is not a letter or a digit is dropped and
/// replaced by a single <c>_</c>; an uppercase letter that directly follows a lowercase letter
/// also starts a new <c>_</c>-separated segment; the result is uppercased and trimmed of leading
/// and trailing separators. An uppercase run is therefore NOT split (<c>HTTPServer</c> becomes
/// <c>HTTPSERVER</c>), a hump inside a segment IS (<c>Users.AdministratorRecoveryUnavailable</c>
/// becomes <c>USERS_ADMINISTRATOR_RECOVERY_UNAVAILABLE</c>), and a digit is not a segment
/// boundary (<c>Users2NotFound</c> becomes <c>USERS2NOT_FOUND</c>). There is NO allow-list and
/// NO placeholder: an unknown code is normalized mechanically and published as it comes out.
///
/// WHY THE NAMESPACE IS NOT <c>ApiResults</c>. A namespace named <c>Application.UnitTests.ApiResults</c>
/// shadows the <c>Web.Api.Infrastructure.ApiResults</c> type it would import, and the repository
/// enforces IDE0065, so the using directive cannot be moved inside the namespace to break the tie.
/// </remarks>
public sealed class NormalizeErrorCodeTests
{
    [Theory]
    // Real wire codes: Domain/Users/UserErrors.cs and Domain/WarehouseDocuments/OpeningDocumentErrors.cs.
    [InlineData("Users.NotFound", "USERS_NOT_FOUND")]
    [InlineData("Users.NotFoundByEmail", "USERS_NOT_FOUND_BY_EMAIL")]
    [InlineData("Users.AdministratorRecoveryUnavailable", "USERS_ADMINISTRATOR_RECOVERY_UNAVAILABLE")]
    [InlineData("OpeningDocuments.WarehouseAlreadyInitialized", "OPENING_DOCUMENTS_WAREHOUSE_ALREADY_INITIALIZED")]
    [InlineData("OpeningDocuments.ReversalBlockedByDownstream", "OPENING_DOCUMENTS_REVERSAL_BLOCKED_BY_DOWNSTREAM")]
    // Several dotted segments.
    [InlineData("Inventory.Counts.Lines.NotFound", "INVENTORY_COUNTS_LINES_NOT_FOUND")]
    // Already normalized: the rule leaves its own output untouched.
    [InlineData("USERS_NOT_FOUND", "USERS_NOT_FOUND")]
    [InlineData("OPENING_DOCUMENTS_WAREHOUSE_ALREADY_INITIALIZED", "OPENING_DOCUMENTS_WAREHOUSE_ALREADY_INITIALIZED")]
    // A run of uppercase letters is one segment, not one segment per letter.
    [InlineData("HTTPServer", "HTTPSERVER")]
    // A trailing acronym splits once, at its first letter.
    [InlineData("UserID", "USER_ID")]
    // A digit is never a segment boundary.
    [InlineData("Users2NotFound", "USERS2NOT_FOUND")]
    // An underscore separates like a dot does.
    [InlineData("Users_NotFound", "USERS_NOT_FOUND")]
    // Repeated separators collapse into one.
    [InlineData("Users..NotFound", "USERS_NOT_FOUND")]
    // Leading and trailing separators are trimmed.
    [InlineData(".Users", "USERS")]
    [InlineData("Users.", "USERS")]
    [InlineData(" Users.NotFound ", "USERS_NOT_FOUND")]
    // Empty and whitespace-only input normalize to the empty string.
    [InlineData("", "")]
    [InlineData("   ", "")]
    public void NormalizeErrorCode_Should_Map_A_Code_To_The_Expected_Upper_Snake_Form(
        string code,
        string expected)
    {
        ApiResults.NormalizeErrorCode(code).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Users.NotFound")]
    [InlineData("OpeningDocuments.WarehouseAlreadyInitialized")]
    [InlineData("USERS_NOT_FOUND")]
    [InlineData("HTTPServer")]
    [InlineData("Users2NotFound")]
    public void NormalizeErrorCode_Should_Be_Idempotent(string code)
    {
        string once = ApiResults.NormalizeErrorCode(code);

        ApiResults.NormalizeErrorCode(once).ShouldBe(once);
    }

    [Fact]
    public void NormalizeErrorCode_Should_Throw_On_A_Null_Code()
    {
        // The implementation reads code.Length with no null guard, so a null code throws rather
        // than producing a wire value. Pinned so the behaviour cannot change unnoticed: every
        // caller in the transport passes a literal, and a null here is a programming error.
        Should.Throw<NullReferenceException>(() => { _ = ApiResults.NormalizeErrorCode(null!); });
    }

    [Fact]
    public void NormalizeErrorCode_Should_Leave_An_Already_Published_Code_Byte_Identical()
    {
        // NEGATIVE CONTROL. These are the codes the API already publishes, so a normalizer that
        // touched them would break the frontend's Arabic error copy, which is keyed on the
        // UPPER_SNAKE form. The control has to survive the rule untouched: same characters, same
        // length, no added or removed separator.
        foreach (string publishedCode in new[]
                 {
                     "REQUEST_VALIDATION_FAILED",
                     "WAREHOUSE_DOCUMENTS_NOT_FOUND",
                     "USERS_NOT_FOUND"
                 })
        {
            string normalized = ApiResults.NormalizeErrorCode(publishedCode);

            normalized.ShouldBe(publishedCode);
            normalized.Length.ShouldBe(publishedCode.Length);
        }
    }

    [Fact]
    public void NormalizeErrorCode_Should_Read_The_Case_Of_The_Code_It_Is_Given()
    {
        // The hump rule looks at the PREVIOUS CHARACTER OF THE INPUT, so the input's own case is
        // part of the rule: the lower-case spelling of a code does not normalize to the same
        // wire value as the PascalCase spelling. "NotFound" splits at the F because the F follows
        // a lower-case "t"; "notfound" does not, because there is no upper-case F at all.
        ApiResults.NormalizeErrorCode("Users.NotFound").ShouldBe("USERS_NOT_FOUND");
        ApiResults.NormalizeErrorCode("users.notfound").ShouldBe("USERS_NOTFOUND");
        ApiResults.NormalizeErrorCode("USERS_NOTFOUND").ShouldBe("USERS_NOTFOUND");
        ApiResults.NormalizeErrorCode("Users.Notfound").ShouldBe("USERS_NOTFOUND");
    }

    [Fact]
    public void NormalizeErrorCode_Should_Not_Replace_An_Unknown_Code_With_A_Fallback()
    {
        // There is NO unknown-code fallback and NO allow-list: the rule is mechanical and total,
        // so an unrecognized code is published under its own normalized name. A placeholder
        // ("UNKNOWN", "UNKNOWN_CODE", "REQUEST_FAILED") would hide the real code from the
        // client, so the ABSENCE of one is pinned here, not just the presence of the output.
        string normalized = ApiResults.NormalizeErrorCode("Totally.Unknown.Code");

        normalized.ShouldBe("TOTALLY_UNKNOWN_CODE");
        normalized.ShouldNotBe("UNKNOWN");
        normalized.ShouldNotBe("UNKNOWN_CODE");
        normalized.ShouldNotBe("REQUEST_FAILED");
    }

    [Fact]
    public void NormalizeErrorCode_Should_Map_Every_Domain_Error_Code_To_Its_Wire_Code()
    {
        // The INPUT side comes from the real domain error factories, not from a hand-typed
        // literal, so this test fails if a domain code changes. The EXPECTED side is the code the
        // client receives. The extra assertion keeps the pair honest: the domain code must NOT
        // already be the wire code, otherwise the normalizer would be doing nothing here.
        (string DomainCode, string WireCode)[] cases =
        [
            (UserErrors.NotFound(Guid.NewGuid()).Code, "USERS_NOT_FOUND"),
            (UserErrors.NotFoundByEmail.Code, "USERS_NOT_FOUND_BY_EMAIL"),
            (UserErrors.Unauthorized().Code, "USERS_UNAUTHORIZED"),
            (WarehouseDocumentErrors.NotFound(Guid.NewGuid()).Code, "WAREHOUSE_DOCUMENTS_NOT_FOUND"),
            (CustodyErrors.NotFound(Guid.NewGuid()).Code, "CUSTODIES_NOT_FOUND")
        ];

        foreach ((string domainCode, string wireCode) in cases)
        {
            domainCode.ShouldNotBe(wireCode);

            ApiResults.NormalizeErrorCode(domainCode).ShouldBe(wireCode);
        }
    }

    [Fact]
    public void CreateErrorResponse_Should_Emit_The_Normalized_Code_On_The_Wire()
    {
        ApiErrorResponse response = ApiResults.CreateErrorResponse(
            new DefaultHttpContext(),
            "Users.NotFound",
            "The user was not found.");

        response.Success.ShouldBeFalse();
        response.Error.Code.ShouldBe("USERS_NOT_FOUND");
        response.Error.Message.ShouldBe("The user was not found.");
    }

    [Fact]
    public void CreateErrorResponse_Should_Publish_A_Domain_Error_Code_As_Its_Wire_Code()
    {
        // The whole path, end to end: a domain error's own code goes into the response builder and
        // comes out as the UPPER_SNAKE code the client's error table is keyed on.
        Error domainError = WarehouseDocumentErrors.NotFound(Guid.NewGuid());

        ApiErrorResponse response = ApiResults.CreateErrorResponse(
            new DefaultHttpContext(),
            domainError.Code,
            domainError.Description);

        response.Error.Code.ShouldBe("WAREHOUSE_DOCUMENTS_NOT_FOUND");
    }

    [Fact]
    public void CreateErrorResponse_Should_Publish_The_Validation_Code_Unchanged()
    {
        // "REQUEST_VALIDATION_FAILED" is the code the transport publishes for a 400
        // (Web.Api/Infrastructure/ApiProblemDetails.cs). It is already in wire form, so
        // normalization must leave it byte-identical or the frontend's Arabic copy for a
        // validation failure would never match.
        ApiErrorResponse response = ApiResults.CreateErrorResponse(
            new DefaultHttpContext(),
            "REQUEST_VALIDATION_FAILED",
            "One or more request values are invalid.");

        response.Error.Code.ShouldBe("REQUEST_VALIDATION_FAILED");
    }
}
