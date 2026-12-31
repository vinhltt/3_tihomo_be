namespace CoreFinance.Domain.Enums;

/// <summary>
///     Origin of a duplicate-submission record; keys of different origins never collide (EN)<br />
///     Nguồn của bản ghi chống gửi trùng; key khác nguồn không đụng nhau (VI)
/// </summary>
public enum IdempotencySource
{
    /// <summary>
    ///     HTTP request, keyed by its Idempotency-Key header (EN)<br />
    ///     Yêu cầu HTTP, key là header Idempotency-Key (VI)
    /// </summary>
    Api = 0,

    /// <summary>
    ///     Queue message, keyed by its BatchId (EN)<br />
    ///     Message từ hàng đợi, key là BatchId (VI)
    /// </summary>
    Message = 1
}
