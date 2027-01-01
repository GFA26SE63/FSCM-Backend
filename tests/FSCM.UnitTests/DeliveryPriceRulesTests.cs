using System.Text.Json;
using System.Text.Json.Nodes;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests;

// Legacy disposition (old multi-purpose facts are replaced, not kept as extra business cases):
// Replan_preserves... -> BILL-REBOOK-01/05; Unscheduled_cartons... -> BILL-REBOOK-02.
// Uses_promised_slot... -> BILL-PROJECT-01/02/06/09/10; Unscheduled_backorder... -> BILL-PROJECT-07.
// Receipt_limits... -> BILL-AT-01/02/08/09; A_later_POD... -> BILL-RECEIPT-01/02.
// One_physical_lot... -> BILL-PRICE-02, BILL-RECEIPT-03, BILL-REPLACE-02, BILL-KEEP-01 (separate targets).
// A_replacement_does_not_consume... -> BILL-PRICE-01/04.
// Contract: docs/delivery-billing.md, especially signed PO ceilings, frozen tables and per-POD settlement.

[Trait("ProductionMethod", "DeliveryPriceRules.Project(DeliveryWave wave, DeliveryWaveLine source, SalesOrderLine line, Product product, DateOnly? productionDate, DateOnly? expirationDate, ShelfLifeDiscountTableView? discounts)")]
public sealed class DeliveryPriceProjectTests
{
    [Fact, Trait("CaseId", "BILL-PROJECT-01"), Trait("Classification", "N")]
    public void Promised_slot_is_used_and_only_relevant_SKU_and_category_tiers_are_captured()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build(3, 4, slot: DeliveryBillingFixture.End.AddHours(-12));
        var result = f.Project(input);
        Assert.Equal(45m, result.RemainingPercent);
        Assert.Equal(90_000m, result.BaseUnitPrice);
        Assert.Equal(72_000m, result.CeilingUnitPrice);
        Assert.Equal(216_000m, result.ProjectedAmount);
        Assert.True(result.MlorEligible);
        using var json = JsonDocument.Parse(result.PolicyJson);
        Assert.Equal(DeliveryBillingFixture.End.AddHours(-12), json.RootElement.GetProperty("EstimatedArrivalAt").GetDateTimeOffset());
        Assert.Equal(3, json.RootElement.GetProperty("Discounts").GetProperty("Tiers").GetArrayLength());
        Assert.Equal(input.Wave.Id, result.WaveId);
        Assert.Equal(input.Source.Id, result.WaveLineId);
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-02"), Trait("Classification", "N")]
    public void Date_only_delivery_uses_Vietnam_day_end_and_SKU_discount_after_trade_discount()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build(4, 4, Guid.NewGuid());
        var result = f.Project(input);
        Assert.Equal(40m, result.RemainingPercent);
        Assert.Equal(90_000m, result.BaseUnitPrice);
        Assert.Equal(72_000m, result.CeilingUnitPrice);
        Assert.Equal(288_000m, result.ProjectedAmount);
        Assert.Equal("Inventory", result.SourceKind);
        Assert.Equal(input.Source.SourceKey, result.SourceKey);
        Assert.Equal(900_000m, input.Line.NetAmount);
        Assert.Equal(10m, input.Line.OrderedQuantity);
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-03"), Trait("Classification", "A")]
    public void A_scheduled_source_without_expiration_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build() with { Expiration = null };
        DeliveryBillingFixture.Conflict(() => f.Project(input), "Thiếu dữ liệu lô, hạn dùng hoặc ngày giao để báo giá SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-04"), Trait("Classification", "A")]
    public void A_source_for_another_product_cannot_be_quoted_for_this_SKU()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build();
        input.Source.ProductId = Guid.NewGuid();
        DeliveryBillingFixture.Conflict(() => f.Project(input), "Thiếu dữ liệu lô, hạn dùng hoặc ngày giao để báo giá SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-05"), Trait("Classification", "A")]
    public void Manufacturing_after_the_promised_day_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build() with { Production = DeliveryBillingFixture.Day.AddDays(1) };
        DeliveryBillingFixture.Conflict(() => f.Project(input), "Thiếu dữ liệu lô, hạn dùng hoặc ngày giao để báo giá SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-06"), Trait("Classification", "A")]
    public void A_discount_does_not_make_a_below_MLOR_source_eligible()
    {
        var f = new DeliveryBillingFixture();
        var result = f.Quote(days: 2);
        Assert.False(result.MlorEligible);
        Assert.Equal(20m, result.RemainingPercent);
        Assert.Equal(63_000m, result.CeilingUnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-07"), Trait("Classification", "B")]
    public void An_unscheduled_backorder_has_no_invented_dates_or_remaining_life()
    {
        var f = new DeliveryBillingFixture();
        var result = f.Quote(scheduled: false);
        Assert.Null(result.ProductionDate);
        Assert.Null(result.ExpirationDate);
        Assert.Null(result.DeliveryDate);
        Assert.False(result.MlorEligible);
        Assert.Equal(0m, result.RemainingPercent);
        Assert.Equal(90_000m, result.CeilingUnitPrice);
        Assert.Equal(270_000m, result.ProjectedAmount);
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-08"), Trait("Classification", "B")]
    public void Zero_ordered_quantity_is_rejected_before_dividing_the_trade_amount()
    {
        var f = new DeliveryBillingFixture();
        var input = f.Build();
        input.Line.OrderedQuantity = 0;
        DeliveryBillingFixture.Conflict(() => f.Project(input), "Thiếu dữ liệu lô, hạn dùng hoặc ngày giao để báo giá SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-09"), Trait("Classification", "B")]
    public void Exactly_the_hour_based_MLOR_is_eligible_even_when_the_ratio_alone_would_be_lower()
    {
        var f = new DeliveryBillingFixture();
        var result = f.Quote(days: 2, slot: DeliveryBillingFixture.End.AddHours(-12));
        Assert.True(result.MlorEligible);
        Assert.Equal(25m, result.RemainingPercent);
        Assert.Equal(63_000m, result.CeilingUnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-PROJECT-10"), Trait("Classification", "B")]
    public void The_upper_discount_band_endpoint_is_exclusive()
    {
        var f = new DeliveryBillingFixture();
        var result = f.Quote(quantity: 1, days: 5);
        Assert.Equal(50m, result.RemainingPercent);
        Assert.Equal(90_000m, result.CeilingUnitPrice);
        Assert.Equal(90_000m, result.ProjectedAmount);
    }

}

[Trait("ProductionMethod", "DeliveryPriceRules.Rebook(IReadOnlyList<DeliveryPriceProjection> signed, IReadOnlyList<DeliveryPriceProjection> proposed)")]
public sealed class DeliveryPriceRebookTests
{
    [Fact, Trait("CaseId", "BILL-REBOOK-01"), Trait("Classification", "N")]
    public void Merged_replacement_sources_keep_every_signed_quantity_and_price_cap()
    {
        var f = new DeliveryBillingFixture();
        var low = f.Quote(2, 4);
        var high = f.Quote(3, 8);
        var target = f.Quote(5, 8);
        var rows = DeliveryPriceRules.Rebook([low, high], [target]);
        Assert.Equal(new decimal[] { 2, 3 }, rows.Select(r => r.Quantity));
        Assert.Equal(new decimal[] { 72_000, 90_000 }, rows.Select(r => r.CeilingUnitPrice));
        Assert.Equal(414_000m, rows.Sum(r => r.ProjectedAmount));
        Assert.Equal(2, rows.Select(r => r.WaveLineId).Distinct().Count());
        Assert.Equal(target.WaveLineId, rows[0].WaveLineId);
        Assert.All(rows, r => Assert.Equal(target.WaveId, r.WaveId));
        Assert.Equal(2m, low.Quantity);
        Assert.Equal(3m, high.Quantity);
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-02"), Trait("Classification", "N")]
    public void Scheduling_an_unsigned_date_uses_the_original_table_not_the_new_proposal_table()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Quote(scheduled: false, nearDiscount: 30, version: 7);
        var target = f.Quote(days: 2, slot: DeliveryBillingFixture.End.AddHours(-12), nearDiscount: 5, version: 8);
        var row = Assert.Single(DeliveryPriceRules.Rebook([original], [target]));
        Assert.Equal(63_000m, row.CeilingUnitPrice);
        Assert.Equal(189_000m, row.ProjectedAmount);
        using var json = JsonDocument.Parse(row.PolicyJson);
        Assert.Equal(7, json.RootElement.GetProperty("Discounts").GetProperty("Table").GetProperty("Version").GetInt32());
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-03"), Trait("Classification", "N")]
    public void An_exact_source_is_consumed_before_a_cheaper_substitute_cap()
    {
        var f = new DeliveryBillingFixture();
        var batch = Guid.NewGuid();
        var low = f.Quote(2, 4);
        var exact = f.Quote(3, 8, batch);
        var target = f.Quote(5, 8, batch);
        var rows = DeliveryPriceRules.Rebook([low, exact], [target]);
        Assert.Equal(new decimal[] { 3, 2 }, rows.Select(r => r.Quantity));
        Assert.Equal(new decimal[] { 90_000, 72_000 }, rows.Select(r => r.CeilingUnitPrice));
        Assert.Equal(414_000m, rows.Sum(r => r.ProjectedAmount));
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-04"), Trait("Classification", "N")]
    public void The_same_wave_is_preferred_before_cheaper_caps_from_other_waves()
    {
        var f = new DeliveryBillingFixture();
        var low = f.Quote(2, 4);
        var high = f.Quote(3, 8);
        var target = f.Quote(5, 8) with { WaveId = high.WaveId };
        var rows = DeliveryPriceRules.Rebook([low, high], [target]);
        Assert.Equal(new decimal[] { 3, 2 }, rows.Select(r => r.Quantity));
        Assert.Equal(new decimal[] { 90_000, 72_000 }, rows.Select(r => r.CeilingUnitPrice));
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-05"), Trait("Classification", "A")]
    public void Replanning_cannot_create_more_quantity_than_the_unused_signed_PO()
    {
        var f = new DeliveryBillingFixture();
        var low = f.Quote(2, 4);
        var high = f.Quote(3, 8);
        var target = f.Quote(6, 8);
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.Rebook([low, high], [target]), "Tổng lượng cần giao vượt cam kết chưa thực hiện của PO.");
        Assert.Equal(2m, low.Quantity);
        Assert.Equal(3m, high.Quantity);
        Assert.Equal(6m, target.Quantity);
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-06"), Trait("Classification", "A")]
    public void A_replacement_below_the_signed_MLOR_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Quote();
        var target = f.Quote(days: 2);
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.Rebook([original], [target]), "Lô thay thế SKU001 không đạt hạn dùng đã cam kết.");
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-07"), Trait("Classification", "A")]
    public void An_absent_signed_policy_does_not_fall_back_to_the_proposed_price()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Quote() with { PolicyJson = "null" };
        var target = f.Quote();
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.Rebook([original], [target]), "Thiếu chính sách giá đã khóa trên PO.");
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-08"), Trait("Classification", "B")]
    public void No_signed_or_proposed_quantities_produce_no_rebooked_rows()
    {
        var f = new DeliveryBillingFixture();
        Assert.Empty(DeliveryPriceRules.Rebook([], []));
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-09"), Trait("Classification", "B")]
    public void An_exact_quantity_match_consumes_one_cap_without_raising_it_for_a_fresher_lot()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Quote(2, 4);
        var target = f.Quote(2, 8);
        var row = Assert.Single(DeliveryPriceRules.Rebook([original], [target]));
        Assert.Equal(2m, row.Quantity);
        Assert.Equal(72_000m, row.CeilingUnitPrice);
        Assert.Equal(144_000m, row.ProjectedAmount);
        Assert.Equal(target.WaveLineId, row.WaveLineId);
    }

    [Fact, Trait("CaseId", "BILL-REBOOK-10"), Trait("Classification", "B")]
    public void A_source_that_loses_its_date_keeps_the_signed_cap_without_inventing_expiry()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Quote();
        var target = f.Quote(scheduled: false);
        var row = Assert.Single(DeliveryPriceRules.Rebook([original], [target]));
        Assert.Null(row.DeliveryDate);
        Assert.Null(row.ExpirationDate);
        Assert.Equal(0m, row.RemainingPercent);
        Assert.Equal(72_000m, row.CeilingUnitPrice);
        Assert.Equal(216_000m, row.ProjectedAmount);
    }

}

[Trait("ProductionMethod", "DeliveryPriceRules.AtReceipt(string policyJson, DateOnly expirationDate, DateTimeOffset receivedAt)")]
public sealed class DeliveryReceiptPriceTests
{
    [Fact, Trait("CaseId", "BILL-AT-01"), Trait("Classification", "N")]
    public void A_fresher_received_lot_is_limited_by_the_signed_PO_cap()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End);
        Assert.Equal(90_000m, result.ActualUnitPrice);
        Assert.Equal(72_000m, result.UnitPrice);
        Assert.Equal(72_000m, result.CeilingUnitPrice);
        Assert.True(result.MlorEligible);
    }

    [Fact, Trait("CaseId", "BILL-AT-02"), Trait("Classification", "N")]
    public void A_larger_near_expiry_discount_reduces_the_payable_price_below_the_cap()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(3), DeliveryBillingFixture.End.AddHours(6));
        Assert.Equal(27.5m, result.RemainingPercent);
        Assert.Equal(63_000m, result.ActualUnitPrice);
        Assert.Equal(63_000m, result.UnitPrice);
        Assert.True(result.MlorEligible);
    }

    [Fact, Trait("CaseId", "BILL-AT-03"), Trait("Classification", "N")]
    public void Later_table_mutation_does_not_change_the_captured_rate_or_version()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        f.LastTable.Tiers.Single(t => t.Scope == "Sku" && t.ProductId == f.Product.Id && t.MinRemainingPercent == 0).DiscountValue = 99;
        f.LastTable.Table.Version = 8;
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(3), DeliveryBillingFixture.End.AddHours(6));
        Assert.Equal(63_000m, result.UnitPrice);
        Assert.Equal(7, result.Discount.Version);
    }

    [Fact, Trait("CaseId", "BILL-AT-04"), Trait("Classification", "N")]
    public void Later_order_price_edits_do_not_replace_the_captured_trade_price()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        f.LastLine.NetAmount = 1_000_000m;
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End);
        Assert.Equal(90_000m, result.ActualUnitPrice);
        Assert.Equal(72_000m, result.UnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-AT-05"), Trait("Classification", "A")]
    public void Malformed_policy_JSON_is_not_interpreted_as_a_current_price()
    {
        var f = new DeliveryBillingFixture();
        Assert.Throws<JsonException>(() => DeliveryPriceRules.AtReceipt("{", DeliveryBillingFixture.Day, DeliveryBillingFixture.End));
    }

    [Fact, Trait("CaseId", "BILL-AT-06"), Trait("Classification", "A")]
    public void A_JSON_null_policy_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.AtReceipt("null", DeliveryBillingFixture.Day, DeliveryBillingFixture.End), "Thiếu chính sách giá đã khóa trên PO.");
    }

    [Fact, Trait("CaseId", "BILL-AT-07"), Trait("Classification", "A")]
    public void Expiry_at_receipt_is_reported_as_ineligible_instead_of_relaxing_MLOR()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day, DeliveryBillingFixture.End);
        Assert.False(result.MlorEligible);
        Assert.Equal(0m, result.RemainingPercent);
    }

    [Fact, Trait("CaseId", "BILL-AT-08"), Trait("Classification", "B")]
    public void Exactly_sixty_remaining_hours_meet_the_captured_minimum()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(2), DeliveryBillingFixture.End.AddHours(-12));
        Assert.True(result.MlorEligible);
        Assert.Equal(25m, result.RemainingPercent);
        Assert.Equal(63_000m, result.UnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-AT-09"), Trait("Classification", "B")]
    public void One_tick_below_the_hour_threshold_is_not_rescued_by_percent_rounding()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(2), DeliveryBillingFixture.End.AddHours(-12).AddTicks(1));
        Assert.False(result.MlorEligible);
        Assert.Equal(25m, result.RemainingPercent);
    }

    [Fact, Trait("CaseId", "BILL-AT-10"), Trait("Classification", "B")]
    public void The_fifty_percent_discount_endpoint_has_no_applicable_tier()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 8);
        var result = DeliveryPriceRules.AtReceipt(quote.PolicyJson, DeliveryBillingFixture.Day.AddDays(5), DeliveryBillingFixture.End);
        Assert.Equal(50m, result.RemainingPercent);
        Assert.Null(result.Discount.Tier);
        Assert.Equal(0m, result.Discount.DiscountAmountPerUnit);
        Assert.Equal(90_000m, result.UnitPrice);
    }

}

[Trait("ProductionMethod", "DeliveryPriceRules.ReceiptParts(Allocation allocation, decimal quantity, DateOnly expirationDate, DateTimeOffset receivedAt, decimal priorQuantity = 0)")]
public sealed class DeliveryReceiptPartTests
{
    [Fact, Trait("CaseId", "BILL-RECEIPT-01"), Trait("Classification", "N")]
    public void POD_can_exceed_the_DO_estimate_but_stays_below_a_higher_signed_PO_cap()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 8, nearDiscount: 5);
        var allocation = f.Allocation(quote, lotDays: 3);
        var before = DeliveryBillingFixture.Snapshot(allocation);
        var part = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 2, DeliveryBillingFixture.Day.AddDays(3), DeliveryBillingFixture.End.AddHours(12)));
        Assert.Equal(85_500m, part.ActualUnitPrice);
        Assert.Equal(85_500m, part.UnitPrice);
        Assert.Equal(171_000m, part.Amount);
        Assert.True(part.MlorEligible);
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-02"), Trait("Classification", "N")]
    public void A_lower_PO_cap_still_applies_when_the_POD_band_is_more_expensive()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 4, nearDiscount: 5);
        var allocation = f.Allocation(quote, lotDays: 3);
        var part = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 2, DeliveryBillingFixture.Day.AddDays(3), DeliveryBillingFixture.End.AddHours(12)));
        Assert.Equal(85_500m, part.ActualUnitPrice);
        Assert.Equal(72_000m, part.UnitPrice);
        Assert.Equal(144_000m, part.Amount);
        Assert.Equal(quote.WaveLineId, part.WaveLineId);
        Assert.True(part.MlorEligible);
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-03"), Trait("Classification", "N")]
    public void Successive_POD_offsets_consume_each_PO_price_portion_once()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, low, high) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        var first = DeliveryPriceRules.ReceiptParts(allocation, 5, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End);
        Assert.Equal(new[] { low.WaveLineId, high.WaveLineId }, first.Select(p => p.WaveLineId));
        Assert.Equal(new decimal[] { 4, 1 }, first.Select(p => p.Quantity));
        Assert.Equal(378_000m, first.Sum(p => p.Amount));
        var last = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 5, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End, 5));
        Assert.Equal(high.WaveLineId, last.WaveLineId);
        Assert.Equal(450_000m, last.Amount);
        Assert.Equal(828_000m, first.Sum(p => p.Amount) + last.Amount);
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-04"), Trait("Classification", "A")]
    public void Negative_received_quantity_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var allocation = f.Allocation(f.Quote());
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.ReceiptParts(allocation, -1, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-05"), Trait("Classification", "A")]
    public void Negative_prior_received_quantity_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var allocation = f.Allocation(f.Quote());
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.ReceiptParts(allocation, 1, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End, -1), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-06"), Trait("Classification", "A")]
    public void A_missing_locked_price_schedule_does_not_fall_back_to_live_prices()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3 };
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.ReceiptParts(allocation, 1, DeliveryBillingFixture.Day, DeliveryBillingFixture.End), "Không đủ số lượng đã khóa giá trên PO.");
        Assert.Null(allocation.BillingPricePartsJson);
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-07"), Trait("Classification", "A")]
    public void Expired_received_parts_remain_MLOR_ineligible()
    {
        var f = new DeliveryBillingFixture();
        var allocation = f.Allocation(f.Quote());
        var row = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 1, DeliveryBillingFixture.Day, DeliveryBillingFixture.End));
        Assert.False(row.MlorEligible);
        Assert.Equal(0m, row.RemainingPercent);
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-08"), Trait("Classification", "B")]
    public void Zero_received_quantity_has_no_price_parts_even_without_a_schedule()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3 };
        Assert.Empty(DeliveryPriceRules.ReceiptParts(allocation, 0, DeliveryBillingFixture.Day, DeliveryBillingFixture.End));
        Assert.Null(allocation.BillingPricePartsJson);
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-09"), Trait("Classification", "B")]
    public void A_POD_one_carton_over_the_remaining_allocation_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryPriceRules.ReceiptParts(allocation, 6, DeliveryBillingFixture.Day.AddDays(8), DeliveryBillingFixture.End, 5), "Số lượng vượt phần phân bổ.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-RECEIPT-10"), Trait("Classification", "B")]
    public void The_exact_captured_MLOR_is_preserved_in_each_receipt_part()
    {
        var f = new DeliveryBillingFixture();
        var allocation = f.Allocation(f.Quote());
        var row = Assert.Single(DeliveryPriceRules.ReceiptParts(allocation, 1, DeliveryBillingFixture.Day.AddDays(2), DeliveryBillingFixture.End.AddHours(-12)));
        Assert.True(row.MlorEligible);
        Assert.Equal(25m, row.RemainingPercent);
        Assert.Equal(63_000m, row.UnitPrice);
        Assert.Equal(63_000m, row.Amount);
    }

}

[Trait("ProductionMethod", "DeliveryAllocationPricing.Price(PricingOrder order, IReadOnlyList<DeliveryPriceProjection> locked)")]
public sealed class DeliveryAllocationPriceTests
{
    [Fact, Trait("CaseId", "BILL-PRICE-01"), Trait("Classification", "N")]
    public void An_exact_physical_lot_reserves_its_price_before_substitutes()
    {
        var f = new DeliveryBillingFixture();
        var batch = Guid.NewGuid();
        var same = f.Quote(4, 4, batch);
        var substitute = f.Quote(6, 8);
        var own = f.Lot(4, 4, batch);
        var other = f.Lot(6, 3);
        var order = new PricingOrder(Guid.NewGuid(), "DO1", [other, own]);
        var result = DeliveryAllocationPricing.Price(order, [same, substitute]);
        Assert.Equal(same.WaveLineId, result.Parts.Single(p => p.BatchId == batch).BillingWaveLineId);
        Assert.Equal(substitute.WaveLineId, result.Parts.Single(p => p.BatchId != batch).BillingWaveLineId);
        Assert.Equal(900_000m, result.BaseAmount);
        Assert.Equal(180_000m, result.ShelfLifeDiscountAmount);
        Assert.Equal(720_000m, result.FinalAmount);
        Assert.Equal(order.RunOrderId, result.RunOrderId);
        Assert.Equal("DO1", result.OrderCode);
    }

    [Fact, Trait("CaseId", "BILL-PRICE-02"), Trait("Classification", "N")]
    public void One_physical_lot_can_consume_two_PO_caps_without_creating_two_allocations()
    {
        var f = new DeliveryBillingFixture();
        var low = f.Quote(4, 4);
        var high = f.Quote(6, 8);
        var lot = f.Lot(10, 8);
        var result = DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [lot]), [high, low]);
        var part = Assert.Single(result.Parts);
        Assert.Equal(lot.BatchId, part.BatchId);
        Assert.Equal(10m, part.Quantity);
        Assert.Null(part.BillingWaveLineId);
        Assert.Equal(828_000m, result.FinalAmount);
        Assert.Equal(900_000m, result.BaseAmount);
        Assert.Equal(72_000m, result.ShelfLifeDiscountAmount);
        Assert.Equal(82_800m, part.FinalNetUnitPrice);
        Assert.Equal(100_000m, part.ListUnitPrice);
        var allocation = new AllocationEntity { BillingPricePartsJson = part.BillingPricePartsJson };
        DeliveryBillingFixture.Portions(allocation, [low.WaveLineId, high.WaveLineId], [4, 6]);
    }

    [Fact, Trait("CaseId", "BILL-PRICE-03"), Trait("Classification", "N")]
    public void The_frozen_table_prices_a_lot_below_its_PO_cap_despite_later_table_edits()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 8);
        f.LastTable.Tiers.Single(t => t.Scope == "Sku" && t.ProductId == f.Product.Id && t.MinRemainingPercent == 30).DiscountValue = 90;
        f.LastTable.Table.Version = 8;
        var result = DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(3, 3)]), [quote]);
        var row = Assert.Single(result.Parts);
        Assert.Equal(72_000m, row.FinalNetUnitPrice);
        Assert.Equal(216_000m, result.FinalAmount);
        Assert.Equal(7, row.DiscountTableVersion);
        Assert.Equal(90_000m, quote.CeilingUnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-PRICE-04"), Trait("Classification", "A")]
    public void More_allocated_cartons_than_signed_caps_are_rejected()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(4);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(5)]), [quote]), "Số lượng phân bổ vượt giá đã xác nhận cho SKU001.");
        Assert.Equal(4m, quote.Quantity);
    }

    [Fact, Trait("CaseId", "BILL-PRICE-05"), Trait("Classification", "A")]
    public void Signed_quantity_left_without_an_allocation_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(4);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(3)]), [quote]), "Đợt giao không khớp số lượng đã xác nhận.");
    }

    [Fact, Trait("CaseId", "BILL-PRICE-06"), Trait("Classification", "A")]
    public void A_corrupted_product_identity_inside_the_policy_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var quote = DeliveryBillingFixture.EditPolicy(f.Quote(), "ProductId", JsonValue.Create(Guid.NewGuid().ToString())!);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot()]), [quote]), "Nguồn và giá đã khóa trên PO không khớp.");
    }

    [Fact, Trait("CaseId", "BILL-PRICE-07"), Trait("Classification", "A")]
    public void A_projection_cap_that_disagrees_with_its_signed_policy_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        quote = DeliveryBillingFixture.EditPolicy(quote, "CeilingUnitPrice", JsonValue.Create(quote.CeilingUnitPrice + 1)!);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot()]), [quote]), "Nguồn và giá đã khóa trên PO không khớp.");
    }

    [Fact, Trait("CaseId", "BILL-PRICE-08"), Trait("Classification", "A")]
    public void A_materialized_lot_below_MLOR_is_rejected_without_lowering_the_threshold()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote();
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(days: 2)]), [quote]), "Lô thay thế không đủ hạn dùng tối thiểu cho SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-PRICE-09"), Trait("Classification", "B")]
    public void Exactly_the_hour_based_MLOR_can_be_priced()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 4, slot: DeliveryBillingFixture.End.AddHours(-12));
        var result = DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(days: 2)]), [quote]);
        Assert.Equal(189_000m, result.FinalAmount);
        Assert.Equal(63_000m, Assert.Single(result.Parts).FinalNetUnitPrice);
    }

    [Fact, Trait("CaseId", "BILL-PRICE-10"), Trait("Classification", "B")]
    public void A_fully_discounted_zero_value_DO_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var quote = f.Quote(days: 2, slot: DeliveryBillingFixture.End.AddHours(-12), nearDiscount: 100);
        Assert.Equal(0m, quote.CeilingUnitPrice);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [f.Lot(days: 2)]), [quote]), "Giá trị DO sau giảm phải lớn hơn 0. Hãy kiểm tra chính sách giá.");
    }

}

[Trait("ProductionMethod", "DeliveryAllocationPricing.Replacement(PricingPart lot, Allocation original, decimal offset)")]
public sealed class DeliveryAllocationReplacementTests
{
    [Fact, Trait("CaseId", "BILL-REPLACE-01"), Trait("Classification", "N")]
    public void A_fresher_replacement_retains_the_single_original_PO_cap()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote());
        var before = DeliveryBillingFixture.Snapshot(original);
        var lot = f.Lot();
        var result = DeliveryAllocationPricing.Replacement(lot, original, 0);
        Assert.Equal(216_000m, result.Amount);
        Assert.Equal(270_000m, result.UncappedAmount);
        Assert.Equal(72_000m, result.FinalNetUnitPrice);
        Assert.Equal(lot.BatchId, result.BatchId);
        Assert.Equal(lot.WarehouseId, result.WarehouseId);
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(original));
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-02"), Trait("Classification", "N")]
    public void Replacing_the_tail_preserves_the_kept_prefix_without_charging_its_cap_again()
    {
        var f = new DeliveryBillingFixture();
        var (original, low, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(original);
        var result = DeliveryAllocationPricing.Replacement(f.Lot(7), original, 3);
        Assert.Equal(612_000m, result.Amount);
        Assert.Equal(630_000m, result.UncappedAmount);
        Assert.Null(result.BillingWaveLineId);
        Assert.Equal(87_428.57m, result.FinalNetUnitPrice);
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(original));
        // The kept prefix is independently tested by BILL-KEEP-01, not executed as another target here.
        Assert.Equal(828_000m, 216_000m + result.Amount);
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-03"), Trait("Classification", "N")]
    public void A_lower_actual_replacement_price_is_passed_through()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote(days: 8));
        var result = DeliveryAllocationPricing.Replacement(f.Lot(days: 3), original, 0);
        Assert.Equal(72_000m, result.FinalNetUnitPrice);
        Assert.Equal(216_000m, result.Amount);
        Assert.Equal(216_000m, result.UncappedAmount);
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-04"), Trait("Classification", "A")]
    public void A_negative_replacement_offset_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote());
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Replacement(f.Lot(), original, -1), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-05"), Trait("Classification", "A")]
    public void Replacement_quantity_above_the_remaining_allocation_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote());
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Replacement(f.Lot(4), original, 0), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-06"), Trait("Classification", "A")]
    public void Missing_original_price_parts_do_not_adopt_current_prices()
    {
        var f = new DeliveryBillingFixture();
        var original = new AllocationEntity { AllocatedQuantity = 3 };
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Replacement(f.Lot(), original, 0), "Không đủ số lượng đã khóa giá trên PO.");
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-07"), Trait("Classification", "A")]
    public void A_replacement_below_the_original_MLOR_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote());
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.Replacement(f.Lot(days: 2), original, 0), "Lô thay thế không đủ hạn dùng tối thiểu cho SKU001.");
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-08"), Trait("Classification", "B")]
    public void The_exact_remaining_tail_can_be_replaced()
    {
        var f = new DeliveryBillingFixture();
        var (original, _, high) = f.Mixed();
        var result = DeliveryAllocationPricing.Replacement(f.Lot(3), original, 7);
        Assert.Equal(270_000m, result.Amount);
        Assert.Equal(high.WaveLineId, result.BillingWaveLineId);
        Assert.Equal(3m, result.Quantity);
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-09"), Trait("Classification", "B")]
    public void A_replacement_at_the_exact_MLOR_is_eligible()
    {
        var f = new DeliveryBillingFixture();
        var original = f.Allocation(f.Quote(slot: DeliveryBillingFixture.End.AddHours(-12)));
        var result = DeliveryAllocationPricing.Replacement(f.Lot(days: 2), original, 0);
        Assert.Equal(189_000m, result.Amount);
        Assert.Equal(25m, result.RemainingPercent);
    }

    [Fact, Trait("CaseId", "BILL-REPLACE-10"), Trait("Classification", "B")]
    public void An_offset_exactly_between_two_PO_prices_starts_at_the_second_price()
    {
        var f = new DeliveryBillingFixture();
        var (original, _, high) = f.Mixed();
        var result = DeliveryAllocationPricing.Replacement(f.Lot(6), original, 4);
        Assert.Equal(540_000m, result.Amount);
        Assert.Equal(high.WaveLineId, result.BillingWaveLineId);
        Assert.Equal(90_000m, result.FinalNetUnitPrice);
    }

}

[Trait("ProductionMethod", "DeliveryAllocationPricing.KeepPortion(Allocation allocation, decimal quantity, decimal offset = 0)")]
public sealed class DeliveryAllocationKeepPortionTests
{
    [Fact, Trait("CaseId", "BILL-KEEP-01"), Trait("Classification", "N")]
    public void Keeping_a_single_prefix_updates_billing_identity_and_combined_discount()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, low, _) = f.Mixed();
        var amount = DeliveryAllocationPricing.KeepPortion(allocation, 3);
        Assert.Equal(216_000m, amount);
        Assert.Equal(low.WaveLineId, allocation.BillingWaveLineId);
        Assert.Equal(28m, allocation.DiscountPercent);
        Assert.Equal(18_000m, allocation.ShelfLifeDiscountPerUnit);
        Assert.Equal(10m, allocation.AllocatedQuantity);
        DeliveryBillingFixture.Portions(allocation, [low.WaveLineId], [3]);
    }

    [Fact, Trait("CaseId", "BILL-KEEP-02"), Trait("Classification", "N")]
    public void Keeping_a_prefix_across_prices_retains_each_quantity_instead_of_pro_rating()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, low, high) = f.Mixed();
        var amount = DeliveryAllocationPricing.KeepPortion(allocation, 5);
        Assert.Equal(378_000m, amount);
        Assert.Null(allocation.BillingWaveLineId);
        Assert.Equal(24.4m, allocation.DiscountPercent);
        Assert.Equal(14_400m, allocation.ShelfLifeDiscountPerUnit);
        DeliveryBillingFixture.Portions(allocation, [low.WaveLineId, high.WaveLineId], [4, 1]);
    }

    [Fact, Trait("CaseId", "BILL-KEEP-03"), Trait("Classification", "N")]
    public void Keeping_a_later_slice_does_not_reuse_the_cheaper_prefix()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, high) = f.Mixed();
        Assert.Equal(450_000m, DeliveryAllocationPricing.KeepPortion(allocation, 5, 5));
        Assert.Equal(high.WaveLineId, allocation.BillingWaveLineId);
        Assert.Equal(10m, allocation.DiscountPercent);
        Assert.Equal(0m, allocation.ShelfLifeDiscountPerUnit);
        DeliveryBillingFixture.Portions(allocation, [high.WaveLineId], [5]);
    }

    [Fact, Trait("CaseId", "BILL-KEEP-04"), Trait("Classification", "A")]
    public void Negative_quantity_is_rejected_without_mutating_the_allocation()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.KeepPortion(allocation, -1), "Số lượng vượt phần phân bổ.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-KEEP-05"), Trait("Classification", "A")]
    public void Negative_offset_is_rejected_without_mutating_the_allocation()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.KeepPortion(allocation, 1, -1), "Số lượng vượt phần phân bổ.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-KEEP-06"), Trait("Classification", "A")]
    public void Missing_price_parts_are_rejected_without_setting_a_partial_billing_identity()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3, UnitPrice = 100_000m };
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.KeepPortion(allocation, 1), "Không đủ số lượng đã khóa giá trên PO.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-KEEP-07"), Trait("Classification", "A")]
    public void A_truncated_price_schedule_is_rejected_even_if_the_inventory_quantity_is_sufficient()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        DeliveryBillingFixture.TruncateToFirstPortion(allocation);
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.KeepPortion(allocation, 5), "Không đủ số lượng đã khóa giá trên PO.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-KEEP-08"), Trait("Classification", "A")]
    public void Malformed_price_JSON_is_propagated_without_rewriting_it()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3, BillingPricePartsJson = "[" };
        var before = DeliveryBillingFixture.Snapshot(allocation);
        Assert.Throws<JsonException>(() => DeliveryAllocationPricing.KeepPortion(allocation, 1));
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-KEEP-09"), Trait("Classification", "B")]
    public void Keeping_exactly_the_first_PO_portion_produces_one_billing_identity()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, low, _) = f.Mixed();
        Assert.Equal(288_000m, DeliveryAllocationPricing.KeepPortion(allocation, 4));
        Assert.Equal(low.WaveLineId, allocation.BillingWaveLineId);
        DeliveryBillingFixture.Portions(allocation, [low.WaveLineId], [4]);
    }

    [Fact, Trait("CaseId", "BILL-KEEP-10"), Trait("Classification", "B")]
    public void Keeping_the_complete_allocation_preserves_the_total_and_both_price_portions()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, low, high) = f.Mixed();
        Assert.Equal(828_000m, DeliveryAllocationPricing.KeepPortion(allocation, 10));
        Assert.Null(allocation.BillingWaveLineId);
        Assert.Equal(17.2m, allocation.DiscountPercent);
        Assert.Equal(7200m, allocation.ShelfLifeDiscountPerUnit);
        DeliveryBillingFixture.Portions(allocation, [low.WaveLineId, high.WaveLineId], [4, 6]);
    }

}

[Trait("ProductionMethod", "DeliveryAllocationPricing.PortionAmount(Allocation allocation, decimal offset, decimal quantity)")]
public sealed class DeliveryAllocationPortionAmountTests
{
    [Fact, Trait("CaseId", "BILL-AMOUNT-01"), Trait("Classification", "N")]
    public void The_first_price_prefix_has_its_own_amount()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        Assert.Equal(216_000m, DeliveryAllocationPricing.PortionAmount(allocation, 0, 3));
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-02"), Trait("Classification", "N")]
    public void A_slice_across_prices_sums_each_frozen_price()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        Assert.Equal(378_000m, DeliveryAllocationPricing.PortionAmount(allocation, 0, 5));
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-03"), Trait("Classification", "N")]
    public void A_tail_starting_inside_the_first_portion_is_not_charged_the_full_first_price_again()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        Assert.Equal(612_000m, DeliveryAllocationPricing.PortionAmount(allocation, 3, 7));
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-04"), Trait("Classification", "A")]
    public void Negative_quantity_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.PortionAmount(allocation, 0, -1), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-05"), Trait("Classification", "A")]
    public void Negative_offset_is_rejected()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.PortionAmount(allocation, -1, 1), "Số lượng vượt phần phân bổ.");
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-06"), Trait("Classification", "A")]
    public void Missing_price_parts_do_not_fall_back_to_allocation_list_price()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3, UnitPrice = 100_000m };
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.PortionAmount(allocation, 0, 1), "Không đủ số lượng đã khóa giá trên PO.");
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-07"), Trait("Classification", "A")]
    public void A_truncated_schedule_is_rejected_instead_of_undercharging_the_slice()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        DeliveryBillingFixture.TruncateToFirstPortion(allocation);
        var before = DeliveryBillingFixture.Snapshot(allocation);
        DeliveryBillingFixture.Conflict(() => DeliveryAllocationPricing.PortionAmount(allocation, 0, 5), "Không đủ số lượng đã khóa giá trên PO.");
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-08"), Trait("Classification", "A")]
    public void Malformed_price_JSON_is_not_treated_as_zero_charge()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3, BillingPricePartsJson = "[" };
        Assert.Throws<JsonException>(() => DeliveryAllocationPricing.PortionAmount(allocation, 0, 1));
        Assert.Equal("[", allocation.BillingPricePartsJson);
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-09"), Trait("Classification", "B")]
    public void A_zero_quantity_slice_has_zero_charge_even_without_a_price_schedule()
    {
        var f = new DeliveryBillingFixture();
        var allocation = new AllocationEntity { AllocatedQuantity = 3 };
        Assert.Equal(0m, DeliveryAllocationPricing.PortionAmount(allocation, 0, 0));
        Assert.Null(allocation.BillingPricePartsJson);
    }

    [Fact, Trait("CaseId", "BILL-AMOUNT-10"), Trait("Classification", "B")]
    public void An_offset_on_the_exact_PO_boundary_uses_only_the_second_price()
    {
        var f = new DeliveryBillingFixture();
        var (allocation, _, _) = f.Mixed();
        var before = DeliveryBillingFixture.Snapshot(allocation);
        Assert.Equal(540_000m, DeliveryAllocationPricing.PortionAmount(allocation, 4, 6));
        Assert.Equal(before, DeliveryBillingFixture.Snapshot(allocation));
    }

}
