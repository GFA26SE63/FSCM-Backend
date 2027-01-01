using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
namespace FSCM.UnitTests.Orders;

[Trait("ProductionMethod", "DeliveryOperationsRules.CustomerSignature(IReadOnlyCollection<DeliveryCustomerWave> waves, bool customerPickup)")]
public sealed class DeliveryCustomerSignatureTests
{
    private static readonly Guid Product = Guid.Parse("c6000000-0000-0000-0000-000000000001");
    private static readonly Guid Warehouse = Guid.Parse("c6000000-0000-0000-0000-000000000002");
    private static readonly Guid OtherProduct = Guid.Parse("c6000000-0000-0000-0000-000000000003");
    private static DeliveryCustomerWave Wave() => new(Warehouse, new(2027, 1, 11), [new(Product, 2)], null, null);
    private static JsonDocument One(DeliveryCustomerWave wave, bool pickup = false)
    {
        using var outer = JsonDocument.Parse(DeliveryOperationsRules.CustomerSignature([wave], pickup));
        Assert.Equal(1, outer.RootElement.GetArrayLength()); return JsonDocument.Parse(outer.RootElement[0].GetString()!);
    }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-01"), Trait("Classification", "N")]
    public void Delivered_order_signature_excludes_warehouse_and_preserves_customer_fields()
    {
        using var json = One(Wave()); var root = json.RootElement; Assert.Equal(JsonValueKind.Null, root.GetProperty("warehouse").ValueKind); Assert.Equal("2027-01-11", root.GetProperty("date").GetString());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("start").ValueKind); Assert.Equal(JsonValueKind.Null, root.GetProperty("end").ValueKind);
        var lines = root.GetProperty("lines"); Assert.Equal(1, lines.GetArrayLength()); Assert.Equal(Product, lines[0].GetProperty("product").GetGuid()); Assert.Equal("2", lines[0].GetProperty("quantity").GetString());
    }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-02"), Trait("Classification", "N")]
    public void Customer_pickup_includes_the_selected_warehouse()
    { using var json = One(Wave(), true); Assert.Equal(Warehouse, json.RootElement.GetProperty("warehouse").GetGuid()); Assert.Equal("2027-01-11", json.RootElement.GetProperty("date").GetString()); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-03"), Trait("Classification", "N")]
    public void Repeated_product_lines_are_summed_into_one_customer_quantity()
    { using var json = One(Wave() with { Lines = [new(Product, 2), new(Product, 3)] }); var lines = json.RootElement.GetProperty("lines"); Assert.Equal(1, lines.GetArrayLength()); Assert.Equal(Product, lines[0].GetProperty("product").GetGuid()); Assert.Equal("5", lines[0].GetProperty("quantity").GetString()); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-04"), Trait("Classification", "N")]
    public void Product_lines_are_sorted_by_identity_before_serialization()
    { using var json = One(Wave() with { Lines = [new(OtherProduct, 3), new(Product, 2)] }); var lines = json.RootElement.GetProperty("lines"); Assert.Equal(2, lines.GetArrayLength()); Assert.Equal(Product, lines[0].GetProperty("product").GetGuid()); Assert.Equal("2", lines[0].GetProperty("quantity").GetString()); Assert.Equal(OtherProduct, lines[1].GetProperty("product").GetGuid()); Assert.Equal("3", lines[1].GetProperty("quantity").GetString()); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-05"), Trait("Classification", "A")]
    public void Null_wave_collection_is_rejected_by_projection()
    { var error = Assert.Throws<ArgumentNullException>(() => DeliveryOperationsRules.CustomerSignature(null!, false)); Assert.Equal("source", error.ParamName); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-06"), Trait("Classification", "A")]
    public void Null_line_collection_is_rejected_by_grouping()
    { var error = Assert.Throws<ArgumentNullException>(() => DeliveryOperationsRules.CustomerSignature([Wave() with { Lines = null! }], false)); Assert.Equal("source", error.ParamName); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-07"), Trait("Classification", "B")]
    public void Empty_wave_collection_has_the_literal_empty_signature() => Assert.Equal("[]", DeliveryOperationsRules.CustomerSignature([], false));
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-08"), Trait("Classification", "B")]
    public void Unscheduled_delivery_preserves_a_null_customer_date()
    { using var json = One(Wave() with { DeliveryDate = null }); Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("date").ValueKind); Assert.Equal("2", json.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetString()); }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-09"), Trait("Classification", "B")]
    public void Booking_instants_are_normalized_to_UTC_in_the_signature()
    {
        using var json = One(Wave() with { SlotStart = new(2027, 1, 11, 9, 0, 0, TimeSpan.FromHours(7)), SlotEnd = new(2027, 1, 11, 10, 0, 0, TimeSpan.FromHours(7)) });
        var start = json.RootElement.GetProperty("start").GetDateTimeOffset(); var end = json.RootElement.GetProperty("end").GetDateTimeOffset(); Assert.Equal(new DateTimeOffset(2027, 1, 11, 2, 0, 0, TimeSpan.Zero), start); Assert.Equal(TimeSpan.Zero, start.Offset); Assert.Equal(new DateTimeOffset(2027, 1, 11, 3, 0, 0, TimeSpan.Zero), end); Assert.Equal(TimeSpan.Zero, end.Offset);
    }
    [Fact, Trait("CaseId", "DELIVERY-SIGNATURE-10"), Trait("Classification", "B")]
    public void Identical_waves_preserve_multiplicity_instead_of_being_deduplicated()
    {
        using var outer = JsonDocument.Parse(DeliveryOperationsRules.CustomerSignature([Wave(), Wave()], false)); Assert.Equal(2, outer.RootElement.GetArrayLength());
        using var first = JsonDocument.Parse(outer.RootElement[0].GetString()!); using var second = JsonDocument.Parse(outer.RootElement[1].GetString()!);
        Assert.Equal("2", first.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetString()); Assert.Equal("2", second.RootElement.GetProperty("lines")[0].GetProperty("quantity").GetString());
    }
}
