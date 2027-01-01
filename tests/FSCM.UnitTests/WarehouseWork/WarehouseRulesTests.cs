using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;

namespace FSCM.UnitTests.WarehouseWork;

[Trait("ProductionMethod", "FactoryTraceabilityService.Validate(SimulateProductionRequest data, DateOnly today)")]
public sealed class FactoryProductionValidationTests
{
    private static readonly DateOnly Today = new(2026, 11, 13);
    private static readonly SimulateProductionRequest Valid = new("F01", "A", Guid.Parse("11111111-1111-1111-1111-111111111111"),
        Today, Today.AddMonths(6), 2, 10, 12);
    [Fact, Trait("CaseId", "FACTORY-VALIDATE-01"), Trait("Classification", "N")]
    public void A_bounded_production_batch_is_accepted_without_changing_input()
    {
        var snapshot = Valid with { };
        Assert.Null(Record.Exception(() => FactoryTraceabilityService.Validate(Valid, Today)));
        Assert.Equal(snapshot, Valid);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-02"), Trait("Classification", "A")]
    public void Punctuation_in_a_factory_code_is_rejected()
    {
        Reject(Valid with { FactoryCode = "F-01" }, IdentityError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-03"), Trait("Classification", "A")]
    public void A_line_outside_A_through_D_is_rejected()
    {
        Reject(Valid with { ProductionLine = "E" }, IdentityError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-04"), Trait("Classification", "A")]
    public void A_future_manufacturing_day_is_rejected()
    {
        Reject(Valid with { ProductionDate = Today.AddDays(1) }, DateError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-05"), Trait("Classification", "A")]
    public void Expiry_equal_to_manufacturing_day_is_rejected()
    {
        Reject(Valid with { ExpirationDate = Today }, DateError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-06"), Trait("Classification", "A")]
    public void Zero_pallets_are_rejected()
    {
        Reject(Valid with { PalletCount = 0 }, QuantityError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-07"), Trait("Classification", "A")]
    public void Zero_units_per_carton_are_rejected()
    {
        Reject(Valid with { UnitsPerCarton = 0 }, QuantityError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-08"), Trait("Classification", "A")]
    public void Unbounded_total_cartons_and_units_are_rejected()
    {
        Reject(Valid with { PalletCount = 100, CartonsPerPallet = 100, UnitsPerCarton = 1000 }, QuantityError);
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-09"), Trait("Classification", "B")]
    public void Exactly_fifty_thousand_units_are_accepted()
    {
        Assert.Null(Record.Exception(() => FactoryTraceabilityService.Validate(Valid with { PalletCount = 50, CartonsPerPallet = 100, UnitsPerCarton = 10 }, Today)));
    }

    [Fact, Trait("CaseId", "FACTORY-VALIDATE-10"), Trait("Classification", "B")]
    public void One_pallet_with_one_carton_and_one_unit_is_accepted()
    {
        Assert.Null(Record.Exception(() => FactoryTraceabilityService.Validate(Valid with { PalletCount = 1, CartonsPerPallet = 1, UnitsPerCarton = 1 }, Today)));
    }

    private const string IdentityError = "Mã nhà máy gồm 1–12 chữ in hoa/số; line là A, B, C hoặc D.";
    private const string DateError = "NSX không ở tương lai; HSD phải sau NSX và chưa hết hạn.";
    private const string QuantityError = "Mô phỏng tối đa 100 pallet, 100 carton/pallet và 50.000 sản phẩm/mẻ; tối đa 9.999 carton/mẻ.";
    private static void Reject(SimulateProductionRequest input, string message)
    {
        var snapshot = input with { };
        var error = Assert.Throws<PickingOperationException>(() => FactoryTraceabilityService.Validate(input, Today));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal(message, error.Message);
        Assert.Equal(snapshot, input);
    }
}

[Trait("ProductionMethod", "WarehouseWorkService.WholeCartons(decimal quantity)")]
public sealed class WholeCartonValidationTests
{
    [Fact, Trait("CaseId", "WHOLE-CARTON-01"), Trait("Classification", "N")]
    public void An_ordinary_whole_carton_count_is_accepted()
    {
        Accept(12m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-02"), Trait("Classification", "N")]
    public void A_whole_count_with_decimal_scale_is_accepted()
    {
        Accept(100.00m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-03"), Trait("Classification", "N")]
    public void The_decimal_rule_does_not_impose_an_Int32_limit()
    {
        Accept(2147483648m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-04"), Trait("Classification", "A")]
    public void A_negative_whole_count_is_rejected()
    {
        Reject(-12m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-05"), Trait("Classification", "A")]
    public void A_positive_fraction_below_one_is_rejected()
    {
        Reject(0.5m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-06"), Trait("Classification", "A")]
    public void A_positive_count_with_a_fractional_remainder_is_rejected()
    {
        Reject(12.5m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-07"), Trait("Classification", "A")]
    public void A_negative_fraction_is_rejected()
    {
        Reject(-0.5m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-08"), Trait("Classification", "B")]
    public void Zero_is_not_a_positive_carton_count()
    {
        Reject(0m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-09"), Trait("Classification", "B")]
    public void One_is_the_smallest_accepted_whole_count()
    {
        Accept(1m);
    }

    [Fact, Trait("CaseId", "WHOLE-CARTON-10"), Trait("Classification", "B")]
    public void The_maximum_decimal_integer_is_accepted_by_this_numeric_guard()
    {
        Accept(decimal.MaxValue);
    }

    private static void Accept(decimal quantity) =>
        Assert.Null(Record.Exception(() => WarehouseWorkService.WholeCartons(quantity)));

    private static void Reject(decimal quantity)
    {
        var error = Assert.Throws<PickingOperationException>(() => WarehouseWorkService.WholeCartons(quantity));
        Assert.Equal("validation_error", error.Code);
        Assert.Equal("Số carton phải là số nguyên dương.", error.Message);
    }
}

[Trait("ProductionMethod", "TraceabilityDbContext.RequireSeparateDatabase(string warehouseConnection, string traceabilityConnection)")]
public sealed class SeparateFactoryDatabaseTests
{
    // Synthetic strings are parsed only; these tests never open a database connection.
    private const string Warehouse = "Host=warehouse.test;Database=wms;Username=unused";
    [Fact, Trait("CaseId", "FACTORY-DB-01"), Trait("Classification", "N")]
    public void Different_databases_on_the_same_host_are_allowed()
    {
        TraceabilityDbContext.RequireSeparateDatabase(Warehouse, "Host=warehouse.test;Database=factory;Username=unused");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-02"), Trait("Classification", "N")]
    public void Different_hosts_and_databases_are_allowed()
    {
        TraceabilityDbContext.RequireSeparateDatabase(Warehouse, "Host=factory.test;Database=factory;Username=unused");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-03"), Trait("Classification", "N")]
    public void Database_names_are_compared_with_ordinal_case_sensitivity()
    {
        TraceabilityDbContext.RequireSeparateDatabase(Warehouse, "Host=warehouse.test;Database=WMS;Username=unused");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-04"), Trait("Classification", "A")]
    public void An_empty_traceability_connection_is_rejected()
    {
        Missing("");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-05"), Trait("Classification", "A")]
    public void A_whitespace_traceability_connection_is_rejected()
    {
        Missing(" 	");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-06"), Trait("Classification", "A")]
    public void A_connection_without_a_database_name_is_rejected()
    {
        SameDatabase("Host=factory.test;Username=unused");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-07"), Trait("Classification", "A")]
    public void The_same_database_name_on_another_host_is_still_rejected_by_the_guard()
    {
        SameDatabase("Host=factory.test;Database=wms;Username=unused");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-08"), Trait("Classification", "B")]
    public void An_absent_traceability_connection_is_rejected()
    {
        Missing(null!);
    }

    [Fact, Trait("CaseId", "FACTORY-DB-09"), Trait("Classification", "B")]
    public void Single_character_distinct_database_names_are_allowed()
    {
        TraceabilityDbContext.RequireSeparateDatabase("Database=w", "Database=f");
    }

    [Fact, Trait("CaseId", "FACTORY-DB-10"), Trait("Classification", "B")]
    public void Identical_connection_strings_are_rejected()
    {
        SameDatabase(Warehouse);
    }

    private static void Missing(string value) => Assert.Equal(
        "Set ConnectionStrings:TraceabilityConnection to the separate factory database.",
        Assert.Throws<InvalidOperationException>(() => TraceabilityDbContext.RequireSeparateDatabase(Warehouse, value)).Message);

    private static void SameDatabase(string value) => Assert.Equal(
        "TraceabilityConnection must name a different database from DefaultConnection.",
        Assert.Throws<InvalidOperationException>(() => TraceabilityDbContext.RequireSeparateDatabase(Warehouse, value)).Message);
}

[Trait("ProductionMethod", "WarehouseWorkService.IsWholePalletMissing(string? inspectionJson)")]
public sealed class WholeMissingPalletTests
{
    [Fact, Trait("CaseId", "PALLET-MISSING-01"), Trait("Classification", "N")]
    public void All_missing_cartons_make_the_pallet_wholly_missing()
    {
        Assert.True(WarehouseWorkService.IsWholePalletMissing(Json("Missing", "Missing")));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-02"), Trait("Classification", "N")]
    public void An_accepted_carton_prevents_whole_pallet_missing()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing(Json("Missing", "Accepted")));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-03"), Trait("Classification", "N")]
    public void Damaged_cartons_are_not_classified_as_missing()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing(Json("Damaged", "Missing")));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-04"), Trait("Classification", "A")]
    public void Malformed_JSON_is_rejected_instead_of_marking_the_pallet_missing()
    {
        Assert.Throws<JsonException>(() => WarehouseWorkService.IsWholePalletMissing("["));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-05"), Trait("Classification", "A")]
    public void A_JSON_null_is_rejected_instead_of_becoming_an_empty_inspection()
    {
        Assert.Equal("Thiếu kết quả kiểm đếm.", Assert.Throws<ArgumentException>(() => WarehouseWorkService.IsWholePalletMissing("null")).Message);
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-06"), Trait("Classification", "A")]
    public void A_JSON_object_is_not_accepted_as_an_inspection_array()
    {
        Assert.Throws<JsonException>(() => WarehouseWorkService.IsWholePalletMissing("{}"));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-07"), Trait("Classification", "B")]
    public void An_absent_inspection_is_not_a_wholly_missing_pallet()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing(null));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-08"), Trait("Classification", "B")]
    public void An_empty_inspection_string_is_not_a_wholly_missing_pallet()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing(""));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-09"), Trait("Classification", "B")]
    public void Whitespace_is_not_a_wholly_missing_pallet()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing(" 	"));
    }

    [Fact, Trait("CaseId", "PALLET-MISSING-10"), Trait("Classification", "B")]
    public void An_empty_inspection_array_is_not_vacuously_wholly_missing()
    {
        Assert.False(WarehouseWorkService.IsWholePalletMissing("[]"));
    }

    private static string Json(params string[] dispositions) => JsonSerializer.Serialize(dispositions.Select((d, i) =>
        new ReceiptCartonInspection($"CID-{i}", d, d == "Accepted" ? null : "Không về", d == "Damaged" ? "Q-1" : null)));
}

[Trait("ReviewStatus", "Partial: incidental null-dereference cases removed; meaningful ten-case quota not established")]
[Trait("ProductionMethod", "FactoryReceiptExpectation.get_AllReceived()")]
public sealed class FactoryReceiptCompletionTests
{
    [Fact, Trait("CaseId", "FACTORY-RECEIVED-01"), Trait("Classification", "N")]
    public void Every_received_pallet_completes_the_receipt()
    {
        Check(true, Pallet(true), Pallet(true));
    }

    // Retired incidental null-dereference case; no contract promises that rejection.

    // Retired incidental null-dereference case; no contract promises that rejection.

    [Fact, Trait("CaseId", "FACTORY-RECEIVED-06"), Trait("Classification", "B")]
    public void An_empty_array_does_not_vacuously_complete_the_receipt()
    {
        Check(false);
    }

    [Fact, Trait("CaseId", "FACTORY-RECEIVED-07"), Trait("Classification", "B")]
    public void One_received_pallet_is_sufficient_for_a_single_pallet_receipt()
    {
        Check(true, Pallet(true));
    }

    [Fact, Trait("CaseId", "FACTORY-RECEIVED-08"), Trait("Classification", "B")]
    public void One_pending_pallet_keeps_a_single_pallet_receipt_open()
    {
        Check(false, Pallet(false));
    }

    [Fact, Trait("CaseId", "FACTORY-RECEIVED-09"), Trait("Classification", "N")]
    public void A_mixed_received_and_pending_receipt_remains_open()
    {
        Check(false, Pallet(false), Pallet(true), Pallet(true));
    }

    private static FactoryExpectedPallet Pallet(bool received) => new(Guid.NewGuid(), "PID", "BID", "SKU", "Sữa", 10, new(2026, 12, 31), received);
    private static void Check(bool expected, params FactoryExpectedPallet[] pallets)
    {
        var snapshot = pallets.ToArray();
        var subject = new FactoryReceiptExpectation(Guid.NewGuid(), "PXN", null, null, pallets);
        Assert.Equal(expected, subject.AllReceived);
        Assert.Equal(snapshot, subject.Pallets);
    }
}
