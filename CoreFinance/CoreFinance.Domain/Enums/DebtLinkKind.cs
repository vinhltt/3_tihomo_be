namespace CoreFinance.Domain.Enums;

/// <summary>
///     Represents why a transaction is linked to a debt. (EN)<br />
///     Biểu thị lý do một giao dịch được gắn với khoản nợ. (VI)
/// </summary>
public enum DebtLinkKind
{
    /// <summary>
    ///     The transaction is a payment of the debt. (EN)<br />
    ///     Giao dịch là một lần thanh toán của khoản nợ. (VI)
    /// </summary>
    Payment,

    /// <summary>
    ///     The transaction is the disbursement of the debt. (EN)<br />
    ///     Giao dịch là khoản giải ngân của khoản nợ. (VI)
    /// </summary>
    Disbursement
}