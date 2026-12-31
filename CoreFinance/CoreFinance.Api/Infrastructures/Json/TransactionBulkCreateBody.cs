using System.Reflection;
using System.Text.Json;
using CoreFinance.Application.DTOs.Transaction;
using CoreFinance.Domain.Constants;
using FluentValidation.Results;

namespace CoreFinance.Api.Infrastructures.Json;

/// <summary>
///     (EN) The JSON body of the bulk create of transactions. Rows stay raw so that every unreadable value of every row
///     is reported; binding the rows directly would stop at the first one.<br />
///     (VI) Body JSON của thao tác tạo lô giao dịch. Các dòng được giữ dạng thô để báo mọi giá trị không đọc được của mọi
///     dòng; bind thẳng các dòng sẽ dừng ở lỗi đầu tiên.
/// </summary>
public sealed class TransactionBulkCreateBody
{
    // UserId and No are never read: the server sets both.
    private static readonly PropertyInfo[] RowProperties = typeof(TransactionCreateRequest).GetProperties()
        .Where(property => property.CanWrite && property.Name is not (nameof(TransactionCreateRequest.UserId)
            or nameof(TransactionCreateRequest.No)))
        .ToArray();

    /// <summary>
    ///     (EN) The account of the whole batch.<br />
    ///     (VI) Account của cả lô.
    /// </summary>
    public Guid AccountId { get; set; }

    /// <summary>
    ///     (EN) The rows, each with the fields of a single create.<br />
    ///     (VI) Các dòng, mỗi dòng gồm các trường như khi tạo một giao dịch.
    /// </summary>
    public List<JsonElement> Items { get; set; } = [];

    /// <summary>
    ///     (EN) Reads the rows. A value that cannot be read is collected instead of thrown, and a date with an offset or Z
    ///     becomes UTC, the stored form; a date without offset is kept as sent.<br />
    ///     (VI) Đọc các dòng. Giá trị không đọc được được gom lại thay vì ném lỗi, và ngày có offset hoặc Z được đổi về
    ///     UTC, dạng được lưu; ngày không có offset giữ nguyên.
    /// </summary>
    /// <param name="options">(EN) The options of the API.<br />(VI) Cấu hình JSON của API.</param>
    public TransactionBulkCreateRequest ToRequest(JsonSerializerOptions options)
    {
        var errors = new List<ValidationFailure>();
        // One row past the limit is enough for the size rule to refuse the batch.
        var rows = Items.Take(CoreFinanceMessages.MaxBatchSize + 1)
            .Select((element, index) => ReadRow(element, $"{nameof(Items)}[{index}]", options, errors))
            .ToList();
        return new TransactionBulkCreateRequest { AccountId = AccountId, Items = rows, ReadErrors = errors };
    }

    private static TransactionCreateRequest? ReadRow(JsonElement element, string path, JsonSerializerOptions options,
        List<ValidationFailure> errors)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            errors.Add(new ValidationFailure(path, CoreFinanceMessages.TransactionBulkRowInvalid));
            return null;
        }

        // Names match regardless of case and the last duplicate wins, as in model binding.
        var values = new Dictionary<string, JsonElement>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var property in element.EnumerateObject())
                values[property.Name] = property.Value;
        }
        catch (InvalidOperationException)
        {
            // A name with an unpaired surrogate, such as "\uD800", cannot be read.
            errors.Add(new ValidationFailure(path, CoreFinanceMessages.TransactionBulkValueUnreadable));
            return null;
        }

        var row = new TransactionCreateRequest();
        foreach (var property in RowProperties)
        {
            if (!values.TryGetValue(property.Name, out var value)) continue;
            try
            {
                property.SetValue(row, value.Deserialize(property.PropertyType, options));
            }
            catch (JsonException)
            {
                errors.Add(new ValidationFailure($"{path}.{property.Name}",
                    CoreFinanceMessages.TransactionBulkValueUnreadable));
            }
        }

        // An offset is read as the local time of the server.
        if (row.TransactionDate.Kind == DateTimeKind.Local)
            row.TransactionDate = row.TransactionDate.ToUniversalTime();
        return row;
    }
}
