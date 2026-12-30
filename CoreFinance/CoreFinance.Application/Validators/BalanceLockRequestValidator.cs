using CoreFinance.Application.DTOs.Account;
using CoreFinance.Domain.Constants;
using FluentValidation;

namespace CoreFinance.Application.Validators;

/// <summary>
///     (EN) Validates a lock to request; whether the version is still current is checked by the lock service.<br />
///     (VI) Kiểm tra yêu cầu lock to; version còn đúng hay không do service khóa kiểm.
/// </summary>
public sealed class BalanceLockRequestValidator : AbstractValidator<BalanceLockRequest>
{
    /// <summary>
    ///     (EN) Requires the version.<br />
    ///     (VI) Bắt buộc có version.
    /// </summary>
    public BalanceLockRequestValidator()
    {
        RuleFor(x => x.Version).NotNull().WithMessage(CoreFinanceMessages.BalanceLockVersionRequired);
    }
}
