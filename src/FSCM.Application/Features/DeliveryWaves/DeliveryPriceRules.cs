using System.Text.Json;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;

namespace FSCM.Application.Features.DeliveryWaves;

public sealed record DeliveryPriceProjection(Guid WaveId, Guid WaveLineId, Guid ProductId, string Sku,
    decimal Quantity, string? SourceKey, string SourceKind, DateOnly? DeliveryDate, DateOnly? ProductionDate,
    DateOnly? ExpirationDate, decimal BaseUnitPrice, decimal RemainingPercent, decimal CeilingUnitPrice,
    string PolicyJson, decimal ProjectedAmount, bool MlorEligible);

public sealed record DeliveryPrice(decimal UnitPrice, decimal ActualUnitPrice, decimal CeilingUnitPrice,
    decimal RemainingPercent, bool MlorEligible, ShelfLifeDiscountMatch Discount);

public sealed record DeliveryReceiptPart(Guid WaveLineId, decimal Quantity, decimal UnitPrice,
    decimal ActualUnitPrice, decimal CeilingUnitPrice, decimal RemainingPercent, bool MlorEligible, decimal Amount);

public static class DeliveryPriceRules
{
    // Only bands relevant to this SKU are captured. A discount table published after acceptance
    // must never change a DO, including a replacement lot that falls in a different band.
    internal sealed record Policy(Guid ProductId, Guid CategoryId, int ShelfLifeHours, decimal MlorRatio,
        int? MlorHours, decimal ListUnitPrice, decimal BaseUnitPrice, DateTimeOffset? EstimatedArrivalAt,
        decimal CeilingUnitPrice, ShelfLifeDiscountTableView? Discounts);

    internal sealed record Portion(Guid WaveLineId, decimal Quantity, Policy Policy, decimal EstimatedUnitPrice = 0);

    public static DeliveryPriceProjection Project(DeliveryWave wave, DeliveryWaveLine source,
        SalesOrderLine line, Product product, DateOnly? productionDate, DateOnly? expirationDate,
        ShelfLifeDiscountTableView? discounts)
    {
        var scheduled = source.SourceKind != "Unscheduled";
        if (line.OrderedQuantity <= 0 || line.NetAmount < 0 || source.Quantity <= 0 ||
            line.ProductId != product.Id || source.ProductId != product.Id || source.DeliveryWaveId != wave.Id ||
            product.ShelfLifeHours <= 0 || scheduled && (wave.DeliveryDate is null || productionDate is null ||
                expirationDate is null || productionDate > wave.DeliveryDate))
            throw OrderOperationException.Conflict($"Thiếu dữ liệu lô, hạn dùng hoặc ngày giao để báo giá {line.SkuSnapshot}.");

        var unit = decimal.Round(line.NetAmount / line.OrderedQuantity, 2, MidpointRounding.AwayFromZero);
        DateTimeOffset? eta = scheduled
            ? wave.SlotEnd ?? BatchExpiration.ExclusiveEnd(wave.DeliveryDate!.Value)
            : null;
        var relevant = discounts is null ? null : new ShelfLifeDiscountTableView(
            new ShelfLifeDiscountTable { Id = discounts.Table.Id, Version = discounts.Table.Version },
            discounts.Tiers.Where(t => t.Scope == ShelfLifeDiscountScopes.Sku && t.ProductId == product.Id ||
                t.Scope == ShelfLifeDiscountScopes.Category && t.ProductCategoryId == product.ProductCategoryId)
                .OrderBy(t => t.Id).ToArray());
        var policy = new Policy(product.Id, product.ProductCategoryId, product.ShelfLifeHours,
            line.MlorMinimumLifeRatio, line.MlorMinimumLifeHours, line.UnitPrice, unit, eta, Vnd(unit), relevant);
        var estimate = eta.HasValue ? Price(policy, BatchExpiration.ExclusiveEnd(expirationDate!.Value), eta.Value) : null;
        var ceiling = estimate?.UnitPrice ?? policy.CeilingUnitPrice;
        return new(wave.Id, source.Id, product.Id, line.SkuSnapshot, source.Quantity, source.SourceKey,
            source.SourceKind, wave.DeliveryDate, productionDate, expirationDate, unit, estimate?.RemainingPercent ?? 0,
            ceiling, JsonSerializer.Serialize(policy with { CeilingUnitPrice = ceiling }),
            Vnd(ceiling * source.Quantity), estimate?.MlorEligible ?? false);
    }

    // Match a changed schedule to the unused quantities of the signed PO. Replanning
    // may change the lot or split a delivery, but cannot sell any carton twice or raise
    // its ceiling. A source with no date yet keeps the original trade price as an estimate.
    public static DeliveryPriceProjection[] Rebook(IReadOnlyList<DeliveryPriceProjection> signed,
        IReadOnlyList<DeliveryPriceProjection> proposed)
    {
        var available = signed.ToDictionary(x => x.WaveLineId, x => x.Quantity);
        var unfilled = proposed.ToDictionary(x => x.WaveLineId, x => x.Quantity);
        var result = new List<DeliveryPriceProjection>();
        foreach (var exact in new[] { true, false })
        foreach (var target in proposed)
        {
            foreach (var source in signed.Where(s => s.ProductId == target.ProductId)
                .OrderByDescending(s => s.WaveId == target.WaveId).ThenBy(s => s.CeilingUnitPrice).ThenBy(s => s.WaveLineId))
            {
                if (exact && (source.SourceKey == null || source.SourceKey != target.SourceKey)) continue;
                var qty = Math.Min(available[source.WaveLineId], unfilled[target.WaveLineId]);
                if (qty == 0) continue;
                var original = Read(source.PolicyJson);
                var eta = Read(target.PolicyJson).EstimatedArrivalAt;
                var price = eta.HasValue && target.ExpirationDate.HasValue ?
                    Price(original, BatchExpiration.ExclusiveEnd(target.ExpirationDate.Value), eta.Value) : null;
                if (price is { MlorEligible: false })
                    throw OrderOperationException.Conflict($"Lô thay thế {target.Sku} không đạt hạn dùng đã cam kết.");
                var cap = price?.UnitPrice ?? original.CeilingUnitPrice;
                result.Add(target with
                {
                    WaveLineId = unfilled[target.WaveLineId] == target.Quantity ? target.WaveLineId : Guid.NewGuid(),
                    Quantity = qty, BaseUnitPrice = original.BaseUnitPrice, CeilingUnitPrice = cap,
                    RemainingPercent = price?.RemainingPercent ?? 0, ProjectedAmount = Vnd(cap * qty),
                    PolicyJson = JsonSerializer.Serialize(original with { EstimatedArrivalAt = eta, CeilingUnitPrice = cap })
                });
                available[source.WaveLineId] -= qty;
                unfilled[target.WaveLineId] -= qty;
                if (unfilled[target.WaveLineId] == 0) break;
            }
        }
        if (unfilled.Values.Any(q => q > 0))
            throw OrderOperationException.Conflict("Tổng lượng cần giao vượt cam kết chưa thực hiện của PO.");
        return result.ToArray();
    }

    public static DeliveryPrice AtReceipt(string policyJson, DateOnly expirationDate, DateTimeOffset receivedAt) =>
        Price(Read(policyJson), BatchExpiration.ExclusiveEnd(expirationDate), receivedAt);

    // Offsets allow multiple PODs for one physical batch without consuming any ceiling twice.
    public static DeliveryReceiptPart[] ReceiptParts(Allocation allocation, decimal quantity, DateOnly expirationDate,
        DateTimeOffset receivedAt, decimal priorQuantity = 0)
    {
        var portions = Slice(allocation, priorQuantity, quantity);
        return portions.Select(part =>
        {
            var actual = Price(part.Policy, BatchExpiration.ExclusiveEnd(expirationDate), receivedAt);
            return new DeliveryReceiptPart(part.WaveLineId, part.Quantity, actual.UnitPrice, actual.ActualUnitPrice,
                actual.CeilingUnitPrice, actual.RemainingPercent, actual.MlorEligible, Vnd(part.Quantity * actual.UnitPrice));
        }).ToArray();
    }

    internal static List<Portion> Slice(Allocation allocation, decimal offset, decimal quantity)
    {
        if (quantity < 0 || offset < 0 || offset + quantity > allocation.AllocatedQuantity)
            throw OrderOperationException.Conflict("Số lượng vượt phần phân bổ.");
        if (quantity == 0) return [];
        var portions = allocation.BillingPricePartsJson is null ? null :
            JsonSerializer.Deserialize<Portion[]>(allocation.BillingPricePartsJson);
        if (portions is null || portions.Sum(x => x.Quantity) < quantity + offset)
            throw OrderOperationException.Conflict("Không đủ số lượng đã khóa giá trên PO.");
        var result = new List<Portion>();
        foreach (var part in portions)
        {
            var skip = Math.Min(offset, part.Quantity);
            offset -= skip;
            var taken = Math.Min(quantity, part.Quantity - skip);
            if (taken > 0) result.Add(part with { Quantity = taken });
            quantity -= taken;
            if (quantity == 0) break;
        }
        return result;
    }

    internal static Policy Read(string policyJson) => JsonSerializer.Deserialize<Policy>(policyJson)
        ?? throw OrderOperationException.Conflict("Thiếu chính sách giá đã khóa trên PO.");

    internal static DeliveryPrice Price(Policy policy, DateTimeOffset expiresAt, DateTimeOffset at)
    {
        var hours = (decimal)(expiresAt - at).TotalHours;
        var eligible = hours > 0 && hours >= Math.Max(policy.MlorRatio * policy.ShelfLifeHours, policy.MlorHours ?? 0);
        var percent = Math.Clamp(decimal.Round(hours / policy.ShelfLifeHours * 100m, 2,
            MidpointRounding.AwayFromZero), 0m, 100m);
        var match = ShelfLifeDiscountService.Match(policy.Discounts, policy.ProductId, policy.CategoryId,
            percent, policy.BaseUnitPrice);
        var actual = Math.Max(0m, Vnd(policy.BaseUnitPrice - Vnd(match.DiscountAmountPerUnit)));
        return new(Math.Min(policy.CeilingUnitPrice, actual), actual, policy.CeilingUnitPrice, percent, eligible, match);
    }

    internal static decimal Vnd(decimal amount) => decimal.Round(amount, 0, MidpointRounding.AwayFromZero);
}
