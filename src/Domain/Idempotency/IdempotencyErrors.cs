using SharedKernel;

namespace Domain.Idempotency;

public static class IdempotencyErrors
{
    public static readonly Error KeyReused = Error.Conflict(
        "Idempotency.KeyReused",
        "تم استخدام Idempotency-Key بالفعل لطلب مختلف.");
}
