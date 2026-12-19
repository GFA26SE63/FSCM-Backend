using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Allocation;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests;

public sealed class DeliveryPriceRulesTests
{
    private readonly Product product = new()
    {
        Id = Guid.NewGuid(), ProductCategoryId = Guid.NewGuid(), ShelfLifeHours = 240
    };

    private static readonly DateOnly Day = new(2027, 1, 10);
    private static readonly DateTimeOffset End = BatchExpiration.ExclusiveEnd(Day);

    private DeliveryPriceProjection Quote(Guid? batch, decimal quantity, int expiresInDays,
        DateTimeOffset? slot = null, bool scheduled = true, decimal nearExpiryDiscount = 30)
    {
        var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryDate = scheduled ? Day : null, SlotEnd = slot };
        var source = new DeliveryWaveLine
        {
            Id = Guid.NewGuid(), DeliveryWaveId = wave.Id, ProductId = product.Id, Quantity = quantity,
            SourceKind = scheduled ? batch.HasValue ? "Inventory" : "Production" : "Unscheduled",
            SourceKey = !scheduled ? null : batch.HasValue ? $"Inventory:{batch}" : $"Production:{Guid.NewGuid()}"
        };
        var line = new SalesOrderLine
        {
            ProductId = product.Id, MlorMinimumLifeRatio = 0.2m, MlorMinimumLifeHours = 60,
            OrderedQuantity = 10, UnitPrice = 100_000m, NetAmount = 900_000m, SkuSnapshot = "SKU001"
        };
        var table = new ShelfLifeDiscountTableView(new ShelfLifeDiscountTable { Id = Guid.NewGuid(), Version = 7 },
        [
            new() { Scope = "Category", ProductCategoryId = product.ProductCategoryId, MinRemainingPercent = 0,
                MaxRemainingPercent = 50, DiscountType = "FixedPerUnit", DiscountValue = 2_000 },
            new() { Scope = "Sku", ProductId = product.Id, MinRemainingPercent = 30,
                MaxRemainingPercent = 50, DiscountType = "Percent", DiscountValue = 20 },
            new() { Scope = "Sku", ProductId = product.Id, MinRemainingPercent = 0,
                MaxRemainingPercent = 30, DiscountType = "Percent", DiscountValue = nearExpiryDiscount }
        ]);
        return DeliveryPriceRules.Project(wave, source, line, product,
            scheduled ? Day.AddDays(expiresInDays - 10) : null,
            scheduled ? Day.AddDays(expiresInDays) : null, table);
    }

    [Fact]
    public void Replan_preserves_each_signed_quantity_and_cap_across_merged_replacement_sources()
    {
        var low = Quote(Guid.NewGuid(), 2, 4);
        var high = Quote(Guid.NewGuid(), 3, 8);
        var substitute = Quote(Guid.NewGuid(), 5, 8);
        var revised = DeliveryPriceRules.Rebook([low, high], [substitute]);
        Assert.Equal(5, revised.Sum(x => x.Quantity));
        Assert.Equal(2, revised.Select(x => x.WaveLineId).Distinct().Count());
        Assert.Equal(2 * 72_000 + 3 * 90_000, revised.Sum(x => x.ProjectedAmount));
        Assert.All(revised, r => Assert.Equal(substitute.WaveId, r.WaveId));
        Assert.Throws<OrderOperationException>(() => DeliveryPriceRules.Rebook([low, high],
            [substitute with { Quantity = 6 }]));
    }

    [Fact]
    public void Unscheduled_cartons_use_original_discount_table_when_scheduled_after_a_table_change()
    {
        var unscheduled = Quote(null, 3, 0, scheduled: false, nearExpiryDiscount: 30);
        var scheduled = Quote(null, 3, 2, End.AddHours(-12), nearExpiryDiscount: 5);
        var revised = Assert.Single(DeliveryPriceRules.Rebook([unscheduled], [scheduled]));
        Assert.Equal(63_000, revised.CeilingUnitPrice);
        Assert.Equal(189_000, revised.ProjectedAmount);
    }

    [Fact]
    public void Uses_promised_slot_then_Vietnam_day_end_and_locks_SKU_over_category_after_trade_discount()
    {
        var inventory = Quote(Guid.NewGuid(), 4, 4);
        var production = Quote(null, 3, 4, End.AddHours(-12));
        Assert.Equal(40m, inventory.RemainingPercent);
        Assert.Equal(45m, production.RemainingPercent);
        Assert.Equal(90_000m, inventory.BaseUnitPrice);
        Assert.Equal(72_000m, production.CeilingUnitPrice);
        Assert.Equal(216_000m, production.ProjectedAmount);
        Assert.Equal(90_000m, Quote(null, 1, 5).CeilingUnitPrice);
        Assert.False(Quote(null, 1, 2).MlorEligible);
        Assert.True(Quote(null, 1, 2, End.AddHours(-12)).MlorEligible);
    }

    [Fact]
    public void Receipt_limits_fresher_lot_and_passes_through_larger_discount_without_relaxing_MLOR()
    {
        var quote = Quote(null, 3, 4);
        var fresh = DeliveryPriceRules.AtReceipt(quote.PolicyJson, Day.AddDays(8), End);
        var aged = DeliveryPriceRules.AtReceipt(quote.PolicyJson, Day.AddDays(2), End.AddHours(-12));
        Assert.Equal(90_000, fresh.ActualUnitPrice);
        Assert.Equal(72_000, fresh.UnitPrice);
        Assert.Equal(63_000, aged.UnitPrice);
        Assert.True(aged.MlorEligible);
        Assert.Equal(7, aged.Discount.Version);
        Assert.False(DeliveryPriceRules.AtReceipt(quote.PolicyJson, Day.AddDays(2), End).MlorEligible);
    }

    [Theory]
    [InlineData(8, 85_500)]
    [InlineData(4, 72_000)]
    public void A_later_POD_uses_the_signed_cap_even_if_the_new_band_costs_more(int quoteDays, int payable)
    {
        var quote = Quote(null, 3, quoteDays, nearExpiryDiscount: 5);
        var lot = Lot(Guid.NewGuid(), 3, 3);
        var part = Assert.Single(DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [lot]), [quote]).Parts);
        Assert.Equal(72_000, part.FinalNetUnitPrice);
        var allocation = new FSCM.Domain.Entities.Allocation { AllocatedQuantity = 3, BillingPricePartsJson = part.BillingPricePartsJson };
        var receipt = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 2, Day.AddDays(3), End.AddHours(12)));
        Assert.Equal(85_500, receipt.ActualUnitPrice);
        Assert.Equal(payable * 2, receipt.Amount);
        Assert.True(receipt.UnitPrice <= quote.CeilingUnitPrice);
        Assert.True(receipt.MlorEligible);
    }

    [Fact]
    public void Unscheduled_backorder_is_an_estimate_without_assumed_expiration()
    {
        var price = Quote(null, 3, 0, scheduled: false);
        Assert.Null(price.ExpirationDate);
        Assert.Null(price.DeliveryDate);
        Assert.False(price.MlorEligible);
        Assert.Equal(270_000, price.ProjectedAmount);
    }

    private PricingPart Lot(Guid batch, decimal quantity, int days) =>
        new(Guid.NewGuid(), batch, Guid.NewGuid(), product.Id, product.ProductCategoryId, "SKU001", quantity,
            End.AddDays(days), product.ShelfLifeHours, 999_000, 888_000);

    [Fact]
    public void One_physical_lot_spans_two_PO_prices_and_partial_receipts_do_not_charge_same_ceiling_twice()
    {
        var first = Quote(null, 4, 4);
        var second = Quote(null, 6, 6);
        var lot = Lot(Guid.NewGuid(), 10, 8);
        var priced = DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [lot]), [second, first]);
        var part = Assert.Single(priced.Parts);
        Assert.Equal(828_000m, priced.FinalAmount);
        Assert.Null(part.BillingWaveLineId);
        var allocation = new FSCM.Domain.Entities.Allocation { AllocatedQuantity = 10, BillingPricePartsJson = part.BillingPricePartsJson };
        var receipt = DeliveryPriceRules.ReceiptParts(allocation, 5, Day.AddDays(8), End);
        Assert.Equal(378_000, receipt.Sum(x => x.Amount));
        var rest = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 5, Day.AddDays(8), End, 5));
        Assert.Equal(second.WaveLineId, rest.WaveLineId);
        Assert.Equal(priced.FinalAmount, rest.Amount + receipt.Sum(x => x.Amount));
        Assert.Throws<OrderOperationException>(() =>
            DeliveryPriceRules.ReceiptParts(allocation, 6, Day.AddDays(8), End, 5));
        var replacement = DeliveryAllocationPricing.Replacement(Lot(Guid.NewGuid(), 7, 8), allocation, 3);
        Assert.Equal(216_000, DeliveryAllocationPricing.KeepPortion(allocation, 3));
        Assert.Equal(first.WaveLineId, allocation.BillingWaveLineId);
        Assert.Equal(612_000m, replacement.Amount);
        Assert.Equal(630_000m, replacement.UncappedAmount);
    }

    [Fact]
    public void A_replacement_does_not_consume_exact_lot_price_or_exceed_PO_quantity()
    {
        var batch = Guid.NewGuid();
        var same = Quote(batch, 4, 4);
        var substitute = Quote(null, 6, 8);
        var lot = Lot(batch, 4, 4);
        var other = Lot(Guid.NewGuid(), 6, 3);
        var priced = DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [other, lot]), [same, substitute]);
        Assert.Equal(same.WaveLineId, priced.Parts.Single(x => x.BatchId == batch).BillingWaveLineId);
        Assert.Equal(substitute.WaveLineId, priced.Parts.Single(x => x.BatchId != batch).BillingWaveLineId);
        Assert.Throws<OrderOperationException>(() => DeliveryAllocationPricing.Price(
            new(Guid.NewGuid(), "DO1", [lot with { Quantity = 5 }]), [same]));
    }
}
