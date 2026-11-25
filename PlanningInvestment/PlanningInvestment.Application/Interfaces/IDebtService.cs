using PlanningInvestment.Application.DTOs.Debt;
using Shared.EntityFramework.BaseEfModels;
using Shared.EntityFramework.DTOs;

namespace PlanningInvestment.Application.Interfaces;

/// <summary>
///     Lifecycle of the debts of the current user. (EN)<br />
///     Vòng đời các khoản nợ của người dùng hiện tại. (VI)
/// </summary>
public interface IDebtService
{
    /// <summary>
    ///     Gets a page of debts in a stable order. (EN)<br />
    ///     Lấy một trang khoản nợ theo thứ tự ổn định. (VI)
    /// </summary>
    Task<IBasePaging<DebtResponse>> GetPagingAsync(IFilterBodyRequest request);

    /// <summary>
    ///     Gets the outstanding principal of the active debts, one total per direction. (EN)<br />
    ///     Lấy dư nợ gốc của các khoản đang hoạt động, mỗi chiều một tổng. (VI)
    /// </summary>
    Task<DebtTotalsResponse> GetTotalsAsync();

    /// <summary>
    ///     Gets one debt. (EN)<br />
    ///     Lấy một khoản nợ. (VI)
    /// </summary>
    Task<DebtResponse> GetAsync(Guid debtId);

    /// <summary>
    ///     Creates a debt, with its disbursement when one is asked for. A disbursement of unknown outcome leaves the debt
    ///     provisioning. (EN)<br />
    ///     Tạo khoản nợ, kèm giải ngân khi được yêu cầu. Giải ngân không rõ kết quả để khoản ở trạng thái đang hoàn tất. (VI)
    /// </summary>
    Task<DebtResponse> CreateAsync(DebtCreateRequest request);

    /// <summary>
    ///     Edits the fields that the status allows. (EN)<br />
    ///     Sửa các field mà trạng thái cho phép. (VI)
    /// </summary>
    Task<DebtResponse> UpdateAsync(Guid debtId, DebtUpdateRequest request);

    /// <summary>
    ///     Closes the debt for good. (EN)<br />
    ///     Đóng khoản nợ, không mở lại được. (VI)
    /// </summary>
    Task<DebtResponse> CloseAsync(Guid debtId);

    /// <summary>
    ///     Tells what deleting the debt does to its disbursement transaction. (EN)<br />
    ///     Cho biết việc xóa khoản làm gì với giao dịch giải ngân. (VI)
    /// </summary>
    Task<DebtDeletePreviewResponse> PreviewDeletionAsync(Guid debtId);

    /// <summary>
    ///     Deletes the debt, or cancels it while it is provisioning. (EN)<br />
    ///     Xóa khoản nợ, hoặc hủy khi khoản đang hoàn tất. (VI)
    /// </summary>
    Task DeleteAsync(Guid debtId);

    /// <summary>
    ///     Finishes the operation that CoreFinance has not confirmed yet. Returns null when that deleted the debt. (EN)<br />
    ///     Hoàn tất thao tác mà CoreFinance chưa xác nhận. Trả null khi thao tác đó đã xóa khoản. (VI)
    /// </summary>
    Task<DebtResponse?> ResyncAsync(Guid debtId);
}
