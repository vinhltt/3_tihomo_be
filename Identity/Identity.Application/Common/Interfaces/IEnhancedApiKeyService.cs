using Identity.Contracts;

namespace Identity.Application.Common.Interfaces;

/// <summary>
/// Interface for Enhanced API Key Service (EN)<br/>
/// Interface cho dịch vụ API Key nâng cao (VI)
/// </summary>
public interface IEnhancedApiKeyService
{
    #region Core CRUD Operations

    /// <summary>
    /// Create simple API key (end users) (EN)<br/>
    /// Tạo API key đơn giản cho end users (VI)
    /// </summary>
    Task<CreateApiKeyResponse> CreateSimpleApiKeyAsync(Guid userId, CreateSimpleApiKeyRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Create new API key with enhanced security features (EN)<br/>
    /// Tạo API key mới với tính năng bảo mật nâng cao (VI)
    /// </summary>
    Task<CreateApiKeyResponse> CreateApiKeyAsync(Guid userId, CreateApiKeyRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Get API key by ID with enhanced details (EN)<br/>
    /// Lấy API key theo ID với thông tin chi tiết nâng cao (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task<ApiKeyResponse> GetApiKeyByIdAsync(Guid userId, Guid apiKeyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Get user's API keys with filtering and pagination (EN)<br/>
    /// Lấy danh sách API key của user với lọc và phân trang (VI)
    /// </summary>
    Task<ListApiKeysResponse> GetUserApiKeysAsync(Guid userId, ListApiKeysQuery query,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Update API key with enhanced properties (EN)<br/>
    /// Cập nhật API key với thuộc tính nâng cao (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task<ApiKeyResponse> UpdateApiKeyAsync(Guid userId, Guid apiKeyId, UpdateApiKeyRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Revoke API key (EN)<br/>
    /// Thu hồi API key (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task RevokeApiKeyAsync(Guid userId, Guid apiKeyId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Delete API key permanently (EN)<br/>
    /// Xóa API key vĩnh viễn (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task DeleteApiKeyAsync(Guid userId, Guid apiKeyId, CancellationToken cancellationToken = default);

    #endregion

    #region Security & Validation

    /// <summary>
    /// Verify API key with enhanced security checks (EN)<br/>
    /// Xác thực API key với kiểm tra bảo mật nâng cao (VI)
    /// </summary>
    Task<VerifyApiKeyResponse> VerifyApiKeyAsync(string rawApiKey, string clientIpAddress,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Rotate API key (generate new key, keep same settings) (EN)<br/>
    /// Xoay API key (tạo key mới, giữ nguyên cài đặt) (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task<RotateApiKeyResponse> RotateApiKeyAsync(Guid userId, Guid apiKeyId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Exchange API key for JWT token (EN)<br/>
    /// Trao đổi API key lấy JWT token (VI)
    /// </summary>
    Task<ApiKeyExchangeResponse> ExchangeApiKeyForJwtAsync(string rawApiKey, string clientIpAddress,
        CancellationToken cancellationToken = default);

    #endregion

    #region Usage Analytics

    /// <summary>
    /// Get usage analytics for API key (EN)<br/>
    /// Lấy phân tích sử dụng cho API key (VI)
    /// </summary>
    /// <param name="userId">Owner taken from the caller's token; a key of another user is treated as not found (EN)<br/>Chủ sở hữu lấy từ token của người gọi; key của user khác coi như không tồn tại (VI)</param>
    /// <exception cref="KeyNotFoundException">The key does not exist or belongs to another user (EN)<br/>Key không tồn tại hoặc thuộc user khác (VI)</exception>
    Task<ApiKeyUsageResponse> GetUsageAnalyticsAsync(Guid userId, Guid apiKeyId, UsageQueryRequest request,
        CancellationToken cancellationToken = default);

    #endregion
} 