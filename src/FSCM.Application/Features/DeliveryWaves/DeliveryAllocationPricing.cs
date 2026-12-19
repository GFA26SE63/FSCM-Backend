using System.Text.Json;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Orders;
using FSCM.Domain.Entities;
using static FSCM.Application.Features.DeliveryWaves.DeliveryPriceRules;

namespace FSCM.Application.Features.DeliveryWaves;

/// <summary>
/// Preserves one physical allocation/reservation per batch. Each carton consumes exactly one
/// accepted ceiling, even when two production sources materialize as a single inventory lot.
/// </summary>
public static class DeliveryAllocationPricing
{
    public static PricedOrder Price(PricingOrder order, IReadOnlyList<DeliveryPriceProjection> locked)
    {
        var prices = new List<PricedPart>();
        var balances = locked.ToDictionary(x => x.WaveLineId, x => x.Quantity);
        foreach (var sku in order.Parts.GroupBy(x => x.ProductId))
        {
            var planned = locked.Where(x => x.ProductId == sku.Key)
                .OrderBy(x => x.CeilingUnitPrice).ThenBy(x => x.WaveLineId).ToArray();
            var lots = sku.OrderBy(x => x.BatchExpiresAt).ThenBy(x => x.BatchId).ToArray();
            var assigned = lots.Select(_ => new List<Portion>()).ToArray();
            // Reserve exact source identities first so a substitute cannot consume another
            // physical lot's price. Substitutes consume remaining PO ceilings in stable order.
            foreach (var exact in new[] { true, false })
            for (var i = 0; i < lots.Length; i++)
            {
                var lot = lots[i];
                var remaining = lot.Quantity - assigned[i].Sum(x => x.Quantity);
                foreach (var source in planned)
                {
                    if (remaining == 0) break;
                    if (exact && source.SourceKey != $"Inventory:{lot.BatchId}") continue;
                    var take = Math.Min(remaining, balances[source.WaveLineId]);
                    if (take <= 0) continue;
                    var policy = Read(source.PolicyJson);
                    if (policy.ProductId != lot.ProductId || source.CeilingUnitPrice != policy.CeilingUnitPrice)
                        throw OrderOperationException.Conflict("Nguồn và giá đã khóa trên PO không khớp.");
                    assigned[i].Add(new(source.WaveLineId, take, policy));
                    balances[source.WaveLineId] -= take;
                    remaining -= take;
                }
                if (!exact && remaining != 0)
                    throw OrderOperationException.Conflict($"Số lượng phân bổ vượt giá đã xác nhận cho {lot.Sku}.");
            }
            for (var i = 0; i < lots.Length; i++)
                prices.Add(PriceLot(lots[i], assigned[i]));
        }
        if (balances.Values.Any(x => x != 0))
            throw OrderOperationException.Conflict("Đợt giao không khớp số lượng đã xác nhận.");
        var gross = Vnd(prices.Sum(x => x.BaseNetUnitPrice * x.Quantity));
        var net = prices.Sum(x => x.Amount);
        if (net <= 0) throw OrderOperationException.Conflict("Giá trị DO sau giảm phải lớn hơn 0. Hãy kiểm tra chính sách giá.");
        return new(order.RunOrderId, order.OrderCode, prices, gross, gross - net, net);
    }

    public static PricedPart Replacement(PricingPart lot, Allocation original, decimal offset) =>
        PriceLot(lot, Slice(original, offset, lot.Quantity));

    // Split the original price schedule alongside the hold. Using a pro-rata amount or copying
    // the full schedule would charge the first (often cheapest) units on both receipts.
    public static decimal KeepPortion(Allocation allocation, decimal quantity, decimal offset = 0)
    {
        var parts = Slice(allocation, offset, quantity);
        allocation.BillingWaveLineId = parts.Count == 1 ? parts[0].WaveLineId : null;
        allocation.BillingPricePartsJson = JsonSerializer.Serialize(parts);
        var net = parts.Sum(x => Vnd(x.Quantity * x.EstimatedUnitPrice));
        var gross = Vnd(allocation.UnitPrice * quantity);
        allocation.DiscountPercent = gross == 0 ? 0 : decimal.Round((gross - net) * 100m / gross, 2, MidpointRounding.AwayFromZero);
        allocation.ShelfLifeDiscountPerUnit = Math.Max(0, parts[0].Policy.BaseUnitPrice -
            decimal.Round(net / quantity, 2, MidpointRounding.AwayFromZero));
        return net;
    }

    public static decimal PortionAmount(Allocation allocation, decimal offset, decimal quantity) =>
        Slice(allocation, offset, quantity).Sum(x => Vnd(x.Quantity * x.EstimatedUnitPrice));

    private static PricedPart PriceLot(PricingPart lot, List<Portion> portions)
    {
        var costs = portions.Select(p => DeliveryPriceRules.Price(p.Policy, lot.BatchExpiresAt,
            p.Policy.EstimatedArrivalAt ?? throw OrderOperationException.Conflict("Chưa có ngày giao để tính giá lô.")))
            .ToArray();
        if (costs.Any(c => !c.MlorEligible))
            throw OrderOperationException.Conflict($"Lô thay thế không đủ hạn dùng tối thiểu cho {lot.Sku}.");
        var policy = portions[0].Policy;
        var first = costs[0];
        var match = first.Discount;
        for (var i = 0; i < costs.Length; i++)
            portions[i] = portions[i] with { EstimatedUnitPrice = costs[i].UnitPrice };
        var amount = portions.Sum(p => Vnd(p.EstimatedUnitPrice * p.Quantity));
        var unit = decimal.Round(amount / lot.Quantity, 2, MidpointRounding.AwayFromZero);
        var explanation = $"Theo hạn dùng tại ngày giao dự kiến. {match.Explanation} " +
            $"Áp dụng giá thấp hơn giữa giá lô và trần PO cho {portions.Count} phần hàng.";
        return new PricedPart(lot.RunLineId, lot.BatchId, lot.WarehouseId, lot.Sku, lot.Quantity,
            lot.BatchExpiresAt, policy.ShelfLifeHours, policy.ListUnitPrice, policy.BaseUnitPrice,
            first.RemainingPercent, match.Tier?.Id, match.Tier?.DiscountType, match.Tier?.DiscountValue,
            Math.Max(0, policy.BaseUnitPrice - unit), unit, amount, match.Version, explanation)
        {
            BillingWaveLineId = portions.Count == 1 ? portions[0].WaveLineId : null,
            BillingPricePartsJson = JsonSerializer.Serialize(portions),
            UncappedAmount = portions.Select((p, i) => Vnd(costs[i].ActualUnitPrice * p.Quantity)).Sum()
        };
    }
}
