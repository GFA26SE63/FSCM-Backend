using System.Text.Json;
using System.Text.Json.Nodes;
using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Domain.Entities;
using AllocationEntity = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests;

internal sealed class DeliveryBillingFixture
{
    internal static readonly DateOnly Day = new(2027, 1, 10);
    // Exclusive end of 10 January in Vietnam, independently specified rather than calculated by the SUT.
    internal static readonly DateTimeOffset End = new(2027, 1, 10, 17, 0, 0, TimeSpan.Zero);
    internal Product Product { get; } = new() { Id = Guid.NewGuid(), ProductCategoryId = Guid.NewGuid(), ShelfLifeHours = 240 };
    internal ShelfLifeDiscountTableView LastTable { get; private set; } = null!;
    internal SalesOrderLine LastLine { get; private set; } = null!;

    internal sealed record Input(DeliveryWave Wave, DeliveryWaveLine Source, SalesOrderLine Line,
        DateOnly? Production, DateOnly? Expiration, ShelfLifeDiscountTableView Table);

    internal Input Build(decimal quantity = 3, int days = 4, Guid? batch = null, bool scheduled = true,
        DateTimeOffset? slot = null, decimal nearDiscount = 30, int version = 7)
    {
        var wave = new DeliveryWave { Id = Guid.NewGuid(), DeliveryDate = scheduled ? Day : null, SlotEnd = slot };
        var source = new DeliveryWaveLine
        {
            Id = Guid.NewGuid(), DeliveryWaveId = wave.Id, ProductId = Product.Id, Quantity = quantity,
            SourceKind = scheduled ? batch.HasValue ? "Inventory" : "Production" : "Unscheduled",
            SourceKey = !scheduled ? null : batch.HasValue ? $"Inventory:{batch}" : $"Production:{Guid.NewGuid()}"
        };
        var line = new SalesOrderLine
        {
            Id = Guid.NewGuid(), ProductId = Product.Id, MlorMinimumLifeRatio = 0.2m, MlorMinimumLifeHours = 60,
            OrderedQuantity = 10, UnitPrice = 100_000m, NetAmount = 900_000m, SkuSnapshot = "SKU001"
        };
        var table = new ShelfLifeDiscountTable { Id = Guid.NewGuid(), Version = version, IsActive = true, EffectiveFrom = End.AddDays(-30) };
        var view = new ShelfLifeDiscountTableView(table,
        [
            new() { Id = Guid.NewGuid(), Scope = "Category", ProductCategoryId = Product.ProductCategoryId,
                MinRemainingPercent = 0, MaxRemainingPercent = 50, DiscountType = "FixedPerUnit", DiscountValue = 2000 },
            new() { Id = Guid.NewGuid(), Scope = "Sku", ProductId = Product.Id,
                MinRemainingPercent = 30, MaxRemainingPercent = 50, DiscountType = "Percent", DiscountValue = 20 },
            new() { Id = Guid.NewGuid(), Scope = "Sku", ProductId = Product.Id,
                MinRemainingPercent = 0, MaxRemainingPercent = 30, DiscountType = "Percent", DiscountValue = nearDiscount },
            new() { Id = Guid.NewGuid(), Scope = "Sku", ProductId = Guid.NewGuid(),
                MinRemainingPercent = 0, MaxRemainingPercent = 100, DiscountType = "Percent", DiscountValue = 99 }
        ]);
        LastTable = view;
        LastLine = line;
        // Ten calendar days including expiration day, consistent with the SKU's 240-hour shelf life.
        return new(wave, source, line, scheduled ? Day.AddDays(days - 9) : null, scheduled ? Day.AddDays(days) : null, view);
    }

    internal DeliveryPriceProjection Project(Input input) => DeliveryPriceRules.Project(input.Wave, input.Source,
        input.Line, Product, input.Production, input.Expiration, input.Table);

    internal DeliveryPriceProjection Quote(decimal quantity = 3, int days = 4, Guid? batch = null,
        bool scheduled = true, DateTimeOffset? slot = null, decimal nearDiscount = 30, int version = 7) =>
        Project(Build(quantity, days, batch, scheduled, slot, nearDiscount, version));

    internal PricingPart Lot(decimal quantity = 3, int days = 8, Guid? batch = null) =>
        new(Guid.NewGuid(), batch ?? Guid.NewGuid(), Guid.NewGuid(), Product.Id, Product.ProductCategoryId, "SKU001", quantity,
            End.AddDays(days), 240, 999_000m, 888_000m);

    internal AllocationEntity Allocation(DeliveryPriceProjection quote, int lotDays = 8)
    {
        var part = Assert.Single(DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [Lot(quote.Quantity, lotDays)]), [quote]).Parts);
        return Entity(part, quote.Quantity);
    }

    internal (AllocationEntity Allocation, DeliveryPriceProjection Low, DeliveryPriceProjection High) Mixed()
    {
        var low = Quote(4, 4);
        var high = Quote(6, 8);
        var part = Assert.Single(DeliveryAllocationPricing.Price(new(Guid.NewGuid(), "DO1", [Lot(10, 8)]), [high, low]).Parts);
        return (Entity(part, 10), low, high);
    }

    private static AllocationEntity Entity(PricedPart part, decimal quantity) => new()
    {
        Id = Guid.NewGuid(), AllocatedQuantity = quantity, UnitPrice = 100_000m,
        BillingWaveLineId = part.BillingWaveLineId, BillingPricePartsJson = part.BillingPricePartsJson
    };

    internal static DeliveryPriceProjection EditPolicy(DeliveryPriceProjection source, string property, JsonNode value)
    {
        var json = JsonNode.Parse(source.PolicyJson)!.AsObject();
        Assert.True(json.ContainsKey(property));
        json[property] = value;
        return source with { PolicyJson = json.ToJsonString() };
    }

    internal static void Conflict(Action call, string message)
    {
        var error = Assert.Throws<OrderOperationException>(call);
        Assert.Equal("conflict", error.Code);
        Assert.Equal(message, error.Message);
    }

    internal static void Portions(AllocationEntity allocation, Guid[] ids, decimal[] quantities)
    {
        using var json = JsonDocument.Parse(allocation.BillingPricePartsJson!);
        var rows = json.RootElement.EnumerateArray().ToArray();
        Assert.Equal(ids, rows.Select(row => row.GetProperty("WaveLineId").GetGuid()));
        Assert.Equal(quantities, rows.Select(row => row.GetProperty("Quantity").GetDecimal()));
    }

    internal static string Snapshot(AllocationEntity allocation) => JsonSerializer.Serialize(allocation);

    internal static void TruncateToFirstPortion(AllocationEntity allocation)
    {
        var json = JsonNode.Parse(allocation.BillingPricePartsJson!)!.AsArray();
        allocation.BillingPricePartsJson = new JsonArray(json[0]!.DeepClone()).ToJsonString();
    }
}
