namespace FSCM.Domain.Authorization;

/// <summary>Transport-to-screen contract. Unknown business operations fail closed.</summary>
public static class ScreenOperationDependencies
{
    /// <summary>Initial mapping only; role saves and REST authorization read the persisted table.</summary>
    public static IReadOnlyList<FSCM.Domain.Entities.ScreenApiMapping> InitialMappings()
    {
        // Defaults describe screen dependencies, never a runtime role ceiling. A screen
        // has the same operation contract for every business data-scope profile,
        // apart from the initial stocktake review separation below.
        var dependencies = SystemRoles.All.SelectMany(role => ApiPermissionCatalog.All.SelectMany(operation =>
            (Rest(operation.Controller, operation.Action, role) ?? [])
                .Where(screen => !screen.StartsWith("mobile-", StringComparison.Ordinal) || operation.InitialRoles.Contains(role))
                .Select(screen => (Screen: screen, Api: operation.Key)))).Distinct().ToArray();
        // Role saves derive API grants from this table. Counting must not implicitly
        // delegate review; a deliberate persisted mapping can delegate it later.
        return SystemRoles.All.SelectMany(role => dependencies
            .Where(mapping => role == SystemRoles.Admin || mapping.Api is not ("api:ProductionPlans.Approve" or "api:ProductionPlans.Reject"))
            .Where(mapping => role == SystemRoles.Admin || mapping.Api is not ("api:Stocktakes.Approve" or "api:Stocktakes.Reject"))
            .Where(mapping => role == SystemRoles.Admin ||
                mapping.Api is not ("api:Shipments.CorrectReceipt" or "api:WarehouseDocuments.ResolveDocumentQuarantine"))
            .Where(mapping => role == SystemRoles.Admin || mapping.Api is not ("api:DeliveryPlans.AllocateNow" or "api:DeliveryPlanning.AllocateNow" or "api:RetailerDeliveryPolicies.Update"))
            .Where(mapping => role is SystemRoles.Admin or SystemRoles.Operator ||
                (mapping.Api is not ("api:Payments.ListPayOsReconciliations" or "api:Payments.ResolvePayOsReconciliation") &&
                 mapping.Api is not ("api:WarehouseDocuments.PreviewPickingLotPrice" or "api:BusinessReports.PickingLotDifferences" or "api:BusinessReports.ProductionVariance") &&
                 !mapping.Api.StartsWith("api:ProductionPlans.", StringComparison.Ordinal) &&
                 !mapping.Api.StartsWith("api:ProductionRecalls.", StringComparison.Ordinal) &&
                 !mapping.Api.StartsWith("api:PurchaseOrderBatches.", StringComparison.Ordinal) &&
                 !mapping.Api.StartsWith("api:DeliveryPlanning.", StringComparison.Ordinal)))
            .Select(mapping =>
            new FSCM.Domain.Entities.ScreenApiMapping
            { BusinessRole = role, ScreenCode = mapping.Screen, ApiCode = mapping.Api })).ToArray();
    }

    public static string[]? Rest(string controller, string action, string? role) => controller switch
    {
        "RetailerDeliveryPolicies" => ["retailers", "orders"],
        "DeliveryPlans" when action is "Get" or "Billing" or "BillingStatuses" or "Confirm" => ["orders", "mobile-rt-orders", "mobile-sales-orders"],
        "DeliveryPlans" => ["orders"],
        "Auth" or "Notifications" => null,
        "Roles" when action == "List" => ["roles", "users"],
        "Roles" => ["roles"],
        "Users" => ["users"],
        // Mobile order screens read only the order step; the controller filters other keys for them.
        "BusinessConfigurations" when action == "List" && role == SystemRoles.Retailer => ["config", "mobile-rt-order-create"],
        "BusinessConfigurations" when action == "List" && role == SystemRoles.Sales => ["config", "mobile-sales-order-create"],
        "BusinessConfigurations" => ["config"],
        "AllocationComparisons" => [SystemScreenKeys.AllocationComparison],
        "Categories" or "FmcgCategoryCatalog" => Catalog(role, "cats"),
        "Products" => Catalog(role, "skus"),
        "MlorConfigurations" => ["catmlor"],
        "Warehouses" when action is "List" or "Get" => ["whs", "regions", "warehouse-inbound", "warehouse-outbound", "warehouse-transfers", "readiness"],
        "Warehouses" => ["whs"],
        "Regions" or "SalesGroups" when action is "List" or "Get" => role == SystemRoles.Sales
            ? ["mobile-sales-home", "mobile-sales-declare", "mobile-sales-retailers"] : ["regions", "users", "whs"],
        "TerritoryAssignments" when action is "GetRetailerSalesOwner" or "SetRetailerSalesOwner" => ["retailers", "regions"],
        "Regions" or "SalesGroups" or "TerritoryAssignments" => ["regions"],
        "TerritoryAccess" => ["mobile-sales-order-create"],
        "Dashboard" => ["dashboard"],
        "Reports" => role == SystemRoles.Sales ? ["mobile-sales-kpi"] : ["kpi", "dashboard"],
        "BusinessReports" => ["reports"],
        "WarehouseLogisticsReports" => ["warehouse-report"],
        "Orders" when action is "Create" or "Availability" => role == SystemRoles.Retailer
            ? ["mobile-rt-order-create"] : role == SystemRoles.Sales ? ["mobile-sales-order-create"] : ["orders"],
        "Orders" when action == "SubmitOffline" => role == SystemRoles.Retailer
            ? ["mobile-rt-order-create"] : ["mobile-sales-sync"],
        "Orders" when action == "ReviseShortage" => role == SystemRoles.Retailer
            ? ["mobile-rt-order-create"] : ["mobile-sales-order-create"],
        "Orders" or "Quotes" => Orders(role),
        "Allocation" => ["allocation", "orders", "warehouse-outbound", "mobile-wk-picking"],
        "DeliveryPlanning" => ["allocation"],
        "PurchaseOrderBatches" => ["allocation"],
        "Payments" when action is "ListPayOsReconciliations" or "ResolvePayOsReconciliation" => ["debts"],
        "Payments" => Payments(role),
        "RetailerReceivables" => ["mobile-rt-payments"],
        "Complaints" => role == SystemRoles.Retailer ? ["mobile-rt-complaints"] : ["complaints"],
        "Refunds" => ["refunds"],
        "Retailers" when action == "SetStorefrontImage" && role == SystemRoles.Sales => ["mobile-sales-declare", "mobile-sales-declarations"],
        "Retailers" when action is "Declare" or "UpdateDeclaration" or "SubmitForReview" =>
            role == SystemRoles.Sales ? ["mobile-sales-declare"] : ["retailers"],
        "Retailers" => role == SystemRoles.Sales
            ? ["mobile-sales-retailers", "mobile-sales-declarations", "mobile-sales-order-create"] : ["retailers"],
        "Promotions" => role == SystemRoles.Sales ? ["mobile-sales-promos", "mobile-sales-order-create"]
            : role == SystemRoles.Retailer ? ["mobile-rt-order-create"] : ["promos"],
        "Pricing" => role == SystemRoles.Retailer ? ["mobile-rt-order-create"]
            : role == SystemRoles.Sales ? ["mobile-sales-order-create"] : ["orders", "skus"],
        "BatchDiscounts" => ["batchpromo"],
        "ShelfLifeDiscounts" => ["config"],
        "TransitTables" or "Eta" => ["config", "whs"],
        "Loyalty" or "LoyaltyCards" => role == SystemRoles.Retailer ? ["mobile-rt-loyalty"] : ["loyalty"],
        "LoyaltyRewards" => role == SystemRoles.Retailer ? ["mobile-rt-gifts"] : ["gifts", "redeem"],
        "LoyaltyRedemptionWorkflow" when action == "Complete" => ["mobile-rt-gifts"],
        "LoyaltyRedemptions" or "LoyaltyRedemptionWorkflow" => role == SystemRoles.Retailer ? ["mobile-rt-gifts"] : ["redeem"],
        "Disposals" or "WriteOffs" => ["disposal"],
        "Stocktakes" when action is "List" or "Warehouses" or "Candidates" or "Get" or "Create" or "SaveCounts"
            or "Submit" or "Refresh" or "Cancel" or "Approve" or "Reject" => [SystemScreenKeys.Stocktakes],
        "InternalTransfers" when action is "List" or "Get" => ["warehouse-transfers", "readiness"],
        "InternalTransfers" => ["warehouse-transfers"],
        "GoodsReceipts" => ["warehouse-inbound"],
        "Inventory" or "InventoryLocks" => ["batches"],
        "ProductionPlans" when action is "List" or "Get" or "Orders" or "Analysis" or "Generate" or "Adjust" or "Approve" or "Reject" => [SystemScreenKeys.ProductionPlans],
        "FactoryTraceability" or "ProductionRecalls" => ["warehouse-trace"],
        "ReplenishmentRequests" => [SystemScreenKeys.WarehouseReplenishment],
        "QrLabels" => role == SystemRoles.Sales ? ["mobile-sales-scan"]
            : role == SystemRoles.Retailer ? ["mobile-rt-scan"]
            : role == SystemRoles.WarehouseKeeper ? ["mobile-wk-label", "warehouse-trace", "batches"] : ["batches"],
        "PickingLists" when action is "List" or "Get" => ["warehouse-outbound", "mobile-wk-picking", "readiness"],
        "PickingLists" => role == SystemRoles.WarehouseKeeper ? ["warehouse-outbound", "mobile-wk-picking"] : ["warehouse-outbound"],
        "WarehouseDocuments" when action is "OpenReturn" or "CollectReturn" => ["warehouse-inbound", "readiness", "complaints"],
        "WarehouseDocuments" when action == "CollectionPhoto" => ["warehouse-inbound", "complaints"],
        "WarehouseDocuments" when action is "ReportDeliveryLoss" or "ConfirmDeliveryLoss" => ["readiness"],
        "WarehouseDocuments" when action is "IssueRedelivery" or "ListRedeliveryIssues" => ["warehouse-outbound"],
        "WarehouseDocuments" when action == "ResolveZeroCollection" => ["complaints"],
        "WarehouseDocuments" when action == "CloseReturnCollection" => ["warehouse-inbound", "complaints"],
        "WarehouseDocuments" when action == "IssueReplacement" => ["warehouse-outbound", "mobile-wk-picking"],
        "WarehouseDocuments" when action is "ListReplacementIssues" or "SaveReplacementPicking" => ["warehouse-outbound", "mobile-wk-picking"],
        "WarehouseDocuments" when action == "CloseUndeliveredReturn" => ["warehouse-inbound", "readiness"],
        "WarehouseDocuments" when action is "ListReturns" or "InspectReturn" or "PostReturn" or "OpenReturnSupplement" => ["warehouse-inbound", "mobile-wk-operations"],
        "WarehouseDocuments" when action == "DisposeReturn" => ["warehouse-inbound"],
        "WarehouseDocuments" when action is "ListDocumentQuarantine" or "ResolveDocumentQuarantine" => ["warehouse-inbound", "warehouse-outbound", "warehouse-transfers"],
        "WarehouseDocuments" when action is "ProposePickingLot" or "PreviewPickingLotPrice" => ["readiness", "warehouse-outbound"],
        "WarehouseDocuments" when action is "ListPickingLotOffers" or "DecidePickingLot" => ["mobile-rt-orders"],
        "WarehouseDocuments" when action is "ListBackorderStops" or "DecideBackorderStop" => ["mobile-rt-orders"],
        "WarehouseDocuments" when action is "SplitPickingBackorder" or "ProposeBackorderStop" => ["readiness", "warehouse-outbound"],
        "WarehouseDocuments" when action is "FactoryPending" or "FactoryPendingDispatches" or "FactoryReceiptGroups" or "PrepareFactoryDispatch" or "PrepareFactory" or "Factory" or "ReceivePallet" or "MissingPallet" or "ScanPallet" => ["warehouse-inbound", "mobile-wk-operations"],
        "WarehouseDocuments" when action is "IssueWorkflow" or "PrepareCartons" or "RemoveCarton" => ["warehouse-outbound", "mobile-wk-picking", "mobile-wk-operations"],
        "WarehouseDocuments" when action == "ReportPickingShortage" => ["warehouse-outbound"],
        "WarehouseDocuments" when action is "ListPickingShortages" or "AcknowledgePickingShortage" => ["readiness", "warehouse-outbound"],
        "WarehouseDocuments" when action is "PickingPallet" or "PickPallet" => ["warehouse-outbound", "warehouse-transfers", "mobile-wk-picking", "mobile-wk-operations"],
        "WarehousePallets" => ["warehouse-trace", "mobile-wk-operations"],
        "WarehouseDocuments" when action is "Scan" or "Post" or "CreateChild" or "CreateRequest" or "Cancel" => ["warehouse-inbound", "warehouse-factory-requests", "warehouse-outbound", "warehouse-transfers", "mobile-wk-operations", "mobile-wk-picking"],
        "WarehouseDocuments" => role == SystemRoles.WarehouseKeeper
            ? ["warehouse-inbound", "warehouse-factory-requests", "warehouse-outbound", "warehouse-transfers", "mobile-wk-operations", "mobile-wk-picking", "mobile-wk-shipped"]
            : ["warehouse-inbound", "warehouse-factory-requests", "warehouse-outbound", "warehouse-transfers"],
        "Shipments" when action == "ConfirmReceipt" => role == SystemRoles.Retailer ? ["mobile-rt-scan"] : ["orders"],
        "Shipments" when action == "CorrectReceipt" => ["orders"],
        "Shipments" when action is "Assign" or "Sync" or "ResolveException" => role == SystemRoles.WarehouseKeeper ? [] : ["readiness"],
        "Shipments" when action == "Dispatch" => ["readiness", "warehouse-outbound", "mobile-wk-picking", "mobile-wk-operations"],
        "Shipments" when action is "ConfirmIssue" or "Dispatch" or "FlagException" => ["warehouse-outbound", "mobile-wk-picking", "mobile-wk-operations"],
        "Shipments" or "Deliveries" => role == SystemRoles.Retailer ? ["mobile-rt-orders", "mobile-rt-scan"]
            : role == SystemRoles.Sales ? ["mobile-sales-orders"]
            : role == SystemRoles.WarehouseKeeper ? controller == "Shipments"
                ? ["warehouse-outbound", "mobile-wk-picking", "mobile-wk-shipped", "readiness"]
                : ["warehouse-outbound", "mobile-wk-picking", "mobile-wk-shipped"] : ["readiness", "orders"],
        "TransportDispatches" when action is "Read" or "AssignTransfer" or "FailTransfer" => ["fleet", "readiness", "warehouse-transfers"],
        "TransportDispatches" => ["fleet"],
        "Map" => role == SystemRoles.Sales ? ["mobile-sales-retailers", "mobile-sales-declare"] : ["regions", "whs"],
        "Mobile" => role == SystemRoles.Retailer ? ["mobile-rt-order-create"] : ["mobile-sales-sync"],
        _ => []
    };

    private static string[] Catalog(string? role, string key) => role == SystemRoles.Sales
        ? ["mobile-sales-products", "mobile-sales-order-create", "mobile-sales-sync"]
        : role == SystemRoles.Retailer ? ["mobile-rt-order-create"] : [key];

    private static string[] Orders(string? role) => role == SystemRoles.Sales
        ? ["mobile-sales-orders"] : role == SystemRoles.Retailer ? ["mobile-rt-orders"]
        : role == SystemRoles.WarehouseKeeper ? ["orders", "warehouse-outbound", "mobile-wk-picking", "readiness"] : ["orders"];

    private static string[] Payments(string? role) => role == SystemRoles.Sales
        ? ["mobile-sales-debts"] : role == SystemRoles.Retailer ? ["mobile-rt-payments"] : ["debts"];
}
