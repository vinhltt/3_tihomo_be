using CoreFinance.Domain.Constants;

namespace CoreFinance.Application.Exceptions;

/// <summary>
///     (EN) The Idempotency-Key of a request already belongs to another account or other content of the same owner.
///     Nothing was written.<br />
///     (VI) Idempotency-Key của yêu cầu đã thuộc về account khác hoặc nội dung khác của cùng owner. Không có gì được ghi.
/// </summary>
public sealed class IdempotencyKeyReusedException()
    : InvalidOperationException(CoreFinanceMessages.IdempotencyKeyReused);
