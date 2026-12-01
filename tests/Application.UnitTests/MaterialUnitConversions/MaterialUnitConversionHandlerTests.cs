using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Materials;
using Application.MaterialUnitConversions.Add;
using Application.MaterialUnitConversions.GetById;
using Application.MaterialUnitConversions.GetByMaterial;
using Application.MaterialUnitConversions.Remove;
using Application.MaterialUnitConversions.Update;
using Application.UnitTests.Abstractions;
using Domain.Common;
using Domain.MaterialCategories;
using Domain.MaterialDomains;
using Domain.MaterialFamilies;
using Domain.Materials;
using Domain.MaterialUnitConversions;
using Domain.UnitsOfMeasure;
using FluentValidation.TestHelper;
using Microsoft.EntityFrameworkCore;
using NSubstitute;
using Shouldly;
using SharedKernel;

namespace Application.UnitTests.MaterialUnitConversions;

public sealed class MaterialUnitConversionHandlerTests : BaseHandlerTest
{
    private static async Task<(Guid MaterialId, Guid BaseUnitId, Guid SourceUnitId)> SeedMaterialAsync(TestDbContext context)
    {
        var domainId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var familyId = Guid.NewGuid();
        var baseUnitId = Guid.NewGuid();
        var sourceUnitId = Guid.NewGuid();
        var materialId = Guid.NewGuid();

        context.MaterialDomains.Add(MaterialDomain.Create(domainId, "Domain", "DOM"));
        context.MaterialCategories.Add(MaterialCategory.Create(categoryId, domainId, null, "Category", "CAT"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(baseUnitId, "Piece", "pc", "Count"));
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(sourceUnitId, "Box", "box", "Count"));
        context.MaterialFamilies.Add(MaterialFamily.Create(familyId, categoryId, "Family", "FAM"));
        context.Materials.Add(Material.Create(
            materialId,
            familyId,
            baseUnitId,
            "مادة",
            "Material",
            $"MAT-{materialId:N}",
            MaterialKind.Consumable,
            TrackingType.Quantity,
            false,
            null));

        await context.SaveChangesAsync();

        return (materialId, baseUnitId, sourceUnitId);
    }

    private static IUserContext CreateUserContext()
    {
        IUserContext userContext = Substitute.For<IUserContext>();
        userContext.UserId.Returns(Guid.NewGuid());
        return userContext;
    }

    private static IScopeAuthorizationService CreateAuthorization(bool authorized)
    {
        IScopeAuthorizationService authorization = Substitute.For<IScopeAuthorizationService>();
        authorization.HasPermissionInScopeAsync(
                Arg.Any<Guid>(),
                Arg.Any<string>(),
                Arg.Any<ScopeType>(),
                Arg.Any<Guid?>(),
                Arg.Any<CancellationToken>())
            .Returns(Task.FromResult(authorized));
        return authorization;
    }

    private static IApplicationTransaction CreateTransaction()
    {
        IApplicationTransaction transaction = Substitute.For<IApplicationTransaction>();
        transaction.ExecuteAsync(Arg.Any<Func<CancellationToken, Task<Result>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result>>>(0)(call.ArgAt<CancellationToken>(1)));
        transaction.ExecuteAsync<Guid>(
                Arg.Any<Func<CancellationToken, Task<Result<Guid>>>>(), Arg.Any<CancellationToken>())
            .Returns(call => call.ArgAt<Func<CancellationToken, Task<Result<Guid>>>>(0)(call.ArgAt<CancellationToken>(1)));
        return transaction;
    }

    private static IMaterialOperationLock CreateMaterialLock()
    {
        IMaterialOperationLock materialLock = Substitute.For<IMaterialOperationLock>();
        materialLock.AcquireAsync(Arg.Any<IEnumerable<Guid>>(), Arg.Any<CancellationToken>()).Returns(Task.CompletedTask);
        return materialLock;
    }

    [Fact]
    public async Task AddMaterialUnitConversion_Should_Succeed_WhenValid()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var handler = new AddMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());

        var command = new AddMaterialUnitConversionCommand(materialId, sourceUnitId, baseUnitId, 10m);

        Result<Guid> result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldNotBe(Guid.Empty);
    }

    [Fact]
    public async Task GetMaterialUnitConversionById_Should_ReturnConversion_WhenExists()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var conversion = MaterialUnitConversion.Create(
            Guid.NewGuid(),
            materialId,
            sourceUnitId,
            baseUnitId,
            12m);
        context.MaterialUnitConversions.Add(conversion);
        await context.SaveChangesAsync();

        IScopeAuthorizationService readAuthorization = Substitute.For<IScopeAuthorizationService>();
        readAuthorization.GetCatalogReadScopeAsync(Arg.Any<Guid>(), Arg.Any<CancellationToken>())
            .Returns(new CatalogReadScope(ScopeType.Enterprise, null));
        var handler = new GetMaterialUnitConversionByIdQueryHandler(context, readAuthorization, CreateUserContext());
        var query = new GetMaterialUnitConversionByIdQuery(materialId, conversion.Id);

        Result<MaterialUnitConversionResponse> result = await handler.Handle(query, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.Id.ShouldBe(conversion.Id);
        result.Value.Factor.ShouldBe(12m);
        result.Value.FromUnitId.ShouldBe(sourceUnitId);
        result.Value.ToBaseUnitId.ShouldBe(baseUnitId);
    }

    [Fact]
    public async Task UpdateMaterialUnitConversion_Should_UpdateFactor_WhenValid()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var conversion = MaterialUnitConversion.Create(
            Guid.NewGuid(),
            materialId,
            sourceUnitId,
            baseUnitId,
            12m);
        context.MaterialUnitConversions.Add(conversion);
        await context.SaveChangesAsync();

        var handler = new UpdateMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());

        var command = new UpdateMaterialUnitConversionCommand(materialId, conversion.Id, 24m, conversion.RowVersion);

        Result result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        conversion.Factor.ShouldBe(24m);
    }

    [Fact]
    public async Task RemoveMaterialUnitConversion_Should_Succeed_WhenAuthorized()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var conversion = MaterialUnitConversion.Create(
            Guid.NewGuid(),
            materialId,
            sourceUnitId,
            baseUnitId,
            12m);
        context.MaterialUnitConversions.Add(conversion);
        await context.SaveChangesAsync();

        var handler = new RemoveMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());

        var command = new RemoveMaterialUnitConversionCommand(materialId, conversion.Id, conversion.RowVersion);

        Result result = await handler.Handle(command, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task RemoveMaterialUnitConversion_Should_NotCrossMaterialBoundary()
    {
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var conversion = MaterialUnitConversion.Create(
            Guid.NewGuid(), materialId, sourceUnitId, baseUnitId, 12m);
        context.MaterialUnitConversions.Add(conversion);
        await context.SaveChangesAsync();

        var handler = new RemoveMaterialUnitConversionCommandHandler(
            context, CreateUserContext(), CreateAuthorization(true), CreateTransaction(), CreateMaterialLock());

        Result result = await handler.Handle(
            new RemoveMaterialUnitConversionCommand(Guid.NewGuid(), conversion.Id, conversion.RowVersion),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        (await context.MaterialUnitConversions.FindAsync(conversion.Id)).ShouldNotBeNull();
    }

    // --- B3: the three binding BDM v1.2.0 conversion rules (unit-level evidence) ---

    [Fact]
    public async Task AddMaterialUnitConversion_Should_Reject_WhenSourceUnitIsTheBaseUnit()
    {
        // Rule (ii): a material's base unit cannot convert to itself.
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, _) = await SeedMaterialAsync(context);

        var handler = new AddMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());

        // FromUnitId == ToBaseUnitId == the material's base unit.
        Result<Guid> result = await handler.Handle(
            new AddMaterialUnitConversionCommand(materialId, baseUnitId, baseUnitId, 5m),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(MaterialUnitConversionErrors.SameUnit.Code);
        (await context.MaterialUnitConversions.CountAsync()).ShouldBe(0);
    }

    [Fact]
    public async Task AddMaterialUnitConversion_Should_Reject_WhenToUnitIsNotTheMaterialBaseUnit()
    {
        // Rule (i): every material owns exactly ONE base unit; a conversion must target it.
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var handler = new AddMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());

        // Source and target both differ from the material's base unit.
        var anotherUnitId = Guid.NewGuid();
        context.UnitsOfMeasure.Add(UnitOfMeasure.Create(anotherUnitId, "Pallet", "plt", "Count"));
        await context.SaveChangesAsync();

        Result<Guid> result = await handler.Handle(
            new AddMaterialUnitConversionCommand(materialId, sourceUnitId, anotherUnitId, 5m),
            CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(MaterialUnitConversionErrors.BaseUnitMismatch.Code);
        (await context.MaterialUnitConversions.CountAsync()).ShouldBe(0);
        _ = baseUnitId;
    }

    [Fact]
    public async Task AddMaterialUnitConversion_Should_Reject_DuplicateMaterialAndSourceUnitPair()
    {
        // Rule (iii): at most ONE conversion per (materialId, fromUnitId).
        await using TestDbContext context = CreateDbContext();
        (Guid materialId, Guid baseUnitId, Guid sourceUnitId) = await SeedMaterialAsync(context);

        var handler = new AddMaterialUnitConversionCommandHandler(
            context,
            CreateUserContext(),
            CreateAuthorization(true),
            CreateTransaction(),
            CreateMaterialLock());
        var command = new AddMaterialUnitConversionCommand(materialId, sourceUnitId, baseUnitId, 10m);

        Result<Guid> first = await handler.Handle(command, CancellationToken.None);

        Result<Guid> second = await handler.Handle(command, CancellationToken.None);

        first.IsSuccess.ShouldBeTrue();
        second.IsFailure.ShouldBeTrue();
        second.Error.Code.ShouldBe(MaterialUnitConversionErrors.AlreadyExists.Code);
        (await context.MaterialUnitConversions.CountAsync(conversion =>
            conversion.MaterialId == materialId && conversion.FromUnitId == sourceUnitId)).ShouldBe(1);
    }

    [Fact]
    public void AddMaterialUnitConversionValidator_Should_Reject_NonPositiveFactor()
    {
        // Rule (iii): the conversion factor must be positive. The validator rejects it here and
        // the database repeats the guarantee with ck_material_unit_conversions_positive_factor.
        var validator = new AddMaterialUnitConversionCommandValidator();

        validator.TestValidate(new AddMaterialUnitConversionCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 0m))
            .ShouldHaveValidationErrorFor(command => command.Factor);
        validator.TestValidate(new AddMaterialUnitConversionCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), -1m))
            .ShouldHaveValidationErrorFor(command => command.Factor);
        validator.TestValidate(new AddMaterialUnitConversionCommand(
                Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), 1m))
            .ShouldNotHaveValidationErrorFor(command => command.Factor);
    }
}
