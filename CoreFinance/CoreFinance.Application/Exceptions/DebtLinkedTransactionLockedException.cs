using CoreFinance.Domain.Constants;
using CoreFinance.Domain.Enums;

namespace CoreFinance.Application.Exceptions;

/// <summary>
///     (EN) A transaction that holds a debt link rejected a change of its locked fields or its deletion. The message tells
///     the user how to unlock it and carries no data of the debt.<br />
///     (VI) Giao dịch đang giữ liên kết nợ từ chối đổi trường bị khóa hoặc bị xóa. Thông báo hướng dẫn người dùng cách mở
///     khóa và không mang dữ liệu của khoản nợ.
/// </summary>
/// <param name="kind">
///     (EN) What the link represents; selects the message unless the lock is permanent.<br />
///     (VI) Ý nghĩa của liên kết; quyết định thông báo trừ khi khóa là vĩnh viễn.
/// </param>
/// <param name="permanent">
///     (EN) Whether the lock can never be undone; wins over the kind.<br />
///     (VI) Khóa có vĩnh viễn hay không; được ưu tiên hơn loại liên kết.
/// </param>
public sealed class DebtLinkedTransactionLockedException(DebtLinkKind? kind, bool permanent)
    : InvalidOperationException(
        permanent ? CoreFinanceMessages.DebtTransactionPermanentlyLocked
        : kind == DebtLinkKind.Disbursement ? CoreFinanceMessages.DebtDisbursementTransactionLocked
        : CoreFinanceMessages.DebtPaymentTransactionLocked);
