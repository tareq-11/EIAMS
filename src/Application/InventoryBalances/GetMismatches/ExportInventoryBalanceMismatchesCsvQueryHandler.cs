using Application.Abstractions.Authentication;
using Application.Abstractions.Authorization;
using Application.Abstractions.Data;
using Application.Abstractions.Messaging;
using Application.InventoryBalances.Reconciliation;
using Application.Reports.Csv;
using FluentValidation;
using SharedKernel;

namespace Application.InventoryBalances.GetMismatches;

internal sealed class ExportInventoryBalanceMismatchesCsvQueryHandler(
    IApplicationDbContext context,
    IUserContext userContext,
    IScopeAuthorizationService authorization,
    IInventoryBalanceMismatchPageReader reader)
    : IQueryHandler<ExportInventoryBalanceMismatchesCsvQuery, CsvReportExportResult>
{
    public async Task<Result<CsvReportExportResult>> Handle(
        ExportInventoryBalanceMismatchesCsvQuery query,
        CancellationToken cancellationToken)
    {
        Result<Guid[]> scopeResult = await InventoryBalanceMismatchScopeResolver.ResolveAsync(
            context, authorization, userContext.UserId, query.WarehouseId, cancellationToken);
        if (scopeResult.IsFailure)
        {
            return Result.Failure<CsvReportExportResult>(scopeResult.Error);
        }

        InventoryBalanceReconciliationResult read = scopeResult.Value.Length == 0
            ? new InventoryBalanceReconciliationResult(
                [], new InventoryBalanceReconciliationSummary(0, 0, 0, 0, 0), 1,
                CsvReportExportLimits.MaximumRows + 1)
            : await reader.ReadAsync(
                scopeResult.Value, query.MaterialId, 1, CsvReportExportLimits.MaximumRows + 1, cancellationToken);

        if (read.Summary.MismatchCount > CsvReportExportLimits.MaximumRows)
        {
            return CsvReportExportLimits.Exceeded(read.Summary.MismatchCount);
        }

        InventoryBalanceMismatchPageResponse page =
            await InventoryBalanceMismatchPresentation.ToPageAsync(context, read, cancellationToken);
        byte[] content = CsvDocumentBuilder.Build(
            [
                "المستودع", "رمز المستودع", "معرّف المستودع", "المادة", "رمز المادة",
                "معرّف المادة", "نوع الفرق", "الكمية المسجلة", "كمية دفتر الحركات",
                "الفرق", "عدد الحركات", "نسخة الرصيد"
            ],
            page.Items.Select(item => (IReadOnlyList<string?>)
            [
                item.WarehouseName,
                item.WarehouseCode,
                item.WarehouseId.ToString("D"),
                item.MaterialNameAr,
                item.MaterialCode,
                item.MaterialId.ToString("D"),
                item.Kind.ToString(),
                item.CachedQuantity.HasValue
                    ? CsvDocumentBuilder.FormatInvariant(item.CachedQuantity.Value)
                    : string.Empty,
                CsvDocumentBuilder.FormatInvariant(item.LedgerQuantity),
                CsvDocumentBuilder.FormatInvariant(item.Difference),
                item.MovementCount.ToString(System.Globalization.CultureInfo.InvariantCulture),
                item.BalanceRowVersion?.ToString(System.Globalization.CultureInfo.InvariantCulture)
            ]));
        return Result.Success(new CsvReportExportResult(
            "inventory-balance-mismatches.csv", content, page.TotalItems));
    }
}

public sealed class ExportInventoryBalanceMismatchesCsvQueryValidator
    : AbstractValidator<ExportInventoryBalanceMismatchesCsvQuery>
{
    public ExportInventoryBalanceMismatchesCsvQueryValidator()
    {
        RuleFor(query => query.WarehouseId).Must(id => id is null || id != Guid.Empty)
            .WithMessage("معرّف المستودع غير صالح.");
        RuleFor(query => query.MaterialId).Must(id => id is null || id != Guid.Empty)
            .WithMessage("معرّف المادة غير صالح.");
    }
}
