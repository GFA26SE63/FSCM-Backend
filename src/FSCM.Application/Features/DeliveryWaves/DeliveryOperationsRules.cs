using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FSCM.Application.Features.Orders;

namespace FSCM.Application.Features.DeliveryWaves;

public static class DeliveryOperationsRules
{
    public static string CustomerSignature(IReadOnlyCollection<DeliveryCustomerWave> waves, bool customerPickup) =>
        JsonSerializer.Serialize(waves.Select(w => JsonSerializer.Serialize(new {
            warehouse = customerPickup ? w.WarehouseId : null, date = w.DeliveryDate,
            start = w.SlotStart?.ToUniversalTime(), end = w.SlotEnd?.ToUniversalTime(),
            lines = w.Lines.GroupBy(l => l.ProductId).OrderBy(g => g.Key).Select(g => new {
                product = g.Key, quantity = g.Sum(l => l.Quantity).ToString("G29", CultureInfo.InvariantCulture) })
        })).Order(StringComparer.Ordinal));

    public static bool DeadlinePassed(DateOnly? deadline, DateTimeOffset now) => deadline.HasValue &&
        DateOnly.FromDateTime(now.ToOffset(TimeSpan.FromHours(7)).DateTime) > deadline.Value;

    public static bool ValidBooking(DateOnly? day, string? reference, DateTimeOffset? start, DateTimeOffset? end) =>
        day.HasValue && !string.IsNullOrWhiteSpace(reference) && reference.Trim().Length <= 100 &&
        start.HasValue && end.HasValue && start < end && end - start <= TimeSpan.FromHours(24) &&
        DateOnly.FromDateTime(start.Value.ToOffset(TimeSpan.FromHours(7)).DateTime) == day.Value;

    public static IReadOnlyList<DeliveryOperationIssue> CheckQuantities(IReadOnlyCollection<decimal> quantities,
        decimal minimumCartons, int maximumDeliveries)
    {
        var result = new List<DeliveryOperationIssue>();
        if (quantities.Count > maximumDeliveries)
            result.Add(new("maximum_deliveries", $"Có {quantities.Count} đợt giao, vượt mức tối đa {maximumDeliveries}.", true));
        if (minimumCartons > 0 && quantities.Any(q => q < minimumCartons))
            result.Add(new("minimum_delivery", $"Có đợt nhỏ hơn mức giao tối thiểu {minimumCartons} thùng; cần lý do duyệt ngoại lệ.", false));
        return result;
    }

    public static void ValidateTerms(DeliveryPlanTerms terms)
    {
        if (terms.HoldHours is < 1 or > 720 || terms.MaximumDeliveries is < 1 or > 100 ||
            terms.MinimumDeliveryCartons < 0 || decimal.Truncate(terms.MinimumDeliveryCartons) != terms.MinimumDeliveryCartons ||
            terms.ExpiryAction is not ("AwaitDecision" or "AutoCancel"))
            throw OrderOperationException.Validation("Điều kiện giao không hợp lệ: giữ nguồn 1–720 giờ, tối đa 1–100 đợt và số thùng nguyên không âm.");
        if (terms.ExpiryAction == "AutoCancel" && !terms.LatestArrivalDate.HasValue)
            throw OrderOperationException.Validation("Tự hủy phần thiếu cần có hạn nhận hàng cuối cùng.");
    }

    public static string Hash(string value) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
