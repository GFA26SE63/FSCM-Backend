using FSCM.Application.Features.Reports;
namespace FSCM.UnitTests.Reports;

[Trait("ProductionMethod", "WarehouseLogisticsReportBuilder.Build(WarehouseLogisticsReportQuery query, DateOnly today, IReadOnlyCollection<WarehouseLogisticsWarehouseRow> warehouses, IReadOnlyCollection<WarehouseLogisticsProductRow> products, IReadOnlyCollection<WarehouseLogisticsBatchRow> batches, IReadOnlyCollection<WarehouseLogisticsMovementRow> movements, IReadOnlyCollection<WarehouseLogisticsMovementRow> lifetime)")]
public sealed class WarehouseLogisticsReportBuilderTests
{
    private static readonly DateOnly Today = new(2027, 1, 11);
    private static readonly Guid Warehouse = Guid.Parse("c5000000-0000-0000-0000-000000000001");
    private static readonly Guid Product = Guid.Parse("c5000000-0000-0000-0000-000000000002");
    private static readonly Guid Other = Guid.Parse("c5000000-0000-0000-0000-000000000003");
    private static readonly Guid Region = Guid.Parse("c5000000-0000-0000-0000-000000000004");
    private static WarehouseLogisticsReportQuery Query(int top = 10, bool all = false) => new(new(2027, 1, 1), Today, Region, top, [Warehouse], all);
    private static WarehouseLogisticsProductRow[] Products => [new(Product, "SKU001", "Milk", 24), new(Other, "SKU002", "Juice", 24)];
    private static WarehouseLogisticsWarehouseRow[] Warehouses => [new(Warehouse, "WH-01", "South", Region, "South region", 2, 3)];
    private static WarehouseLogisticsReport Build(WarehouseLogisticsBatchRow[]? batches = null, WarehouseLogisticsMovementRow[]? moves = null, WarehouseLogisticsMovementRow[]? lifetime = null, WarehouseLogisticsReportQuery? query = null)
        => WarehouseLogisticsReportBuilder.Build(query ?? Query(), Today, Warehouses, Products, batches ?? [], moves ?? [], lifetime ?? []);
    private static WarehouseLogisticsMovementRow Move(Guid product, string type, decimal delta) => new(Warehouse, product, type, delta);
    private static void Header(WarehouseLogisticsReport result, int top = 10)
    {
        Assert.Equal(new DateOnly(2027, 1, 1), result.FromDate); Assert.Equal(Today, result.ToDate); Assert.Equal(Region, result.RegionId); Assert.Equal(top, result.Top);
        var warehouse = Assert.Single(result.Warehouses); Assert.Equal(Warehouse, warehouse.Id); Assert.Equal("WH-01", warehouse.Code); Assert.Equal("South", warehouse.Name); Assert.Equal(Region, warehouse.RegionId); Assert.Equal("South region", warehouse.RegionName); Assert.Equal(2, warehouse.DriverCount); Assert.Equal(3, warehouse.VehicleCount);
    }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-01"), Trait("Classification", "N")]
    public void Period_sales_outrank_larger_lifetime_sales()
    {
        var result = Build(moves: [Move(Product, "SalesIssue", -3), Move(Other, "SalesIssue", -5)], lifetime: [Move(Product, "SalesIssue", -100), Move(Other, "SalesIssue", -5)]);
        Header(result); Assert.Equal(new[] { new WarehouseLogisticsProduct(Other, "SKU002", "Juice", 1, 5), new WarehouseLogisticsProduct(Product, "SKU001", "Milk", 2, 3) }, result.TopProducts);
        Assert.Equal(new[] { 5m, 3m }, Assert.Single(result.Warehouses).Products.Select(x => x.SalesIssue));
    }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-02"), Trait("Classification", "N")]
    public void Lifetime_sales_fill_the_ranking_when_period_has_no_sales()
    { var result = Build(lifetime: [Move(Product, "SalesIssue", -2), Move(Other, "SalesIssue", -10)]); Header(result); Assert.Equal(new[] { Other, Product }, result.TopProducts.Select(x => x.ProductId)); Assert.Equal(new[] { 0m, 0m }, result.TopProducts.Select(x => x.SoldQuantity)); Assert.Equal(new[] { 1, 2 }, result.TopProducts.Select(x => x.Rank)); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-03"), Trait("Classification", "N")]
    public void Current_stock_fills_the_ranking_without_any_sales_history()
    { var result = Build(batches: [new(Warehouse, Product, new(2027, 1, 20), 2, 0), new(Warehouse, Other, new(2027, 1, 20), 10, 0)]); Header(result); Assert.Equal(new[] { Other, Product }, result.TopProducts.Select(x => x.ProductId)); Assert.Equal(new[] { 10m, 2m }, Assert.Single(result.Warehouses).Products.Select(x => x.Valid)); Assert.All(result.TopProducts, p => Assert.Equal(0m, p.SoldQuantity)); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-04"), Trait("Classification", "N")]
    public void Locked_stock_is_removed_before_expiry_buckets_and_ledger_columns_are_separate()
    {
        var result = Build(batches: [new(Warehouse, Product, new(2027, 1, 9), 10, 2), new(Warehouse, Product, Today, 20, 3), new(Warehouse, Product, new(2027, 1, 20), 30, 5)],
            moves: [Move(Product, "PurchaseReceipt", 10), Move(Product, "AdjustmentIncrease", 4), Move(Product, "SalesIssue", -3), Move(Product, "AdjustmentDecrease", -2), Move(Product, "WriteOff", -1)],
            lifetime: [Move(Product, "WriteOff", -9), Move(Product, "SalesIssue", -13)]);
        Header(result); Assert.Equal(new WarehouseLogisticsProduct(Product, "SKU001", "Milk", 1, 3), Assert.Single(result.TopProducts));
        Assert.Equal(new WarehouseLogisticsProductStock(Product, "SKU001", "Milk", 1, 60, 25, 17, 8, 10, 9, 10, 4, 3, 2, 1), Assert.Single(Assert.Single(result.Warehouses).Products));
    }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-05"), Trait("Classification", "A")]
    public void Duplicate_product_identity_is_rejected_by_the_dictionary_construction()
    { Assert.Throws<ArgumentException>(() => WarehouseLogisticsReportBuilder.Build(Query(), Today, Warehouses, [Products[0], Products[0]], [], [], [])); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-06"), Trait("Classification", "A")]
    public void Null_product_collection_is_rejected_by_dictionary_materialization()
    { var error = Assert.Throws<ArgumentNullException>(() => WarehouseLogisticsReportBuilder.Build(Query(), Today, Warehouses, null!, [], [], [])); Assert.Equal("source", error.ParamName); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-07"), Trait("Classification", "B")]
    public void Empty_inputs_return_an_empty_report_with_the_requested_header()
    { var result = WarehouseLogisticsReportBuilder.Build(Query(), Today, [], [], [], [], []); Assert.Empty(result.TopProducts); Assert.Empty(result.Warehouses); Assert.Equal(new DateOnly(2027, 1, 1), result.FromDate); Assert.Equal(Today, result.ToDate); Assert.Equal(Region, result.RegionId); Assert.Equal(10, result.Top); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-08"), Trait("Classification", "B")]
    public void Top_one_retains_only_the_best_selling_product_in_every_warehouse()
    { var result = Build(moves: [Move(Product, "SalesIssue", -1), Move(Other, "SalesIssue", -2)], query: Query(1)); Header(result, 1); Assert.Equal(Other, Assert.Single(result.TopProducts).ProductId); Assert.Equal(Other, Assert.Single(Assert.Single(result.Warehouses).Products).ProductId); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-09"), Trait("Classification", "B")]
    public void All_SKUs_bypasses_a_zero_top_limit()
    { var result = Build(moves: [Move(Product, "SalesIssue", -1), Move(Other, "SalesIssue", -2)], query: Query(0, true)); Header(result, 0); Assert.Equal(new[] { Other, Product }, result.TopProducts.Select(x => x.ProductId)); Assert.Equal(new[] { 1, 2 }, Assert.Single(result.Warehouses).Products.Select(x => x.Rank)); }
    [Fact, Trait("CaseId", "LOGISTICS-BUILD-10"), Trait("Classification", "B")]
    public void Zero_on_hand_without_sales_does_not_qualify_a_product_for_ranking()
    { var result = Build(batches: [new(Warehouse, Product, Today, 0, 0)]); Header(result); Assert.Empty(result.TopProducts); Assert.Empty(Assert.Single(result.Warehouses).Products); }
}
