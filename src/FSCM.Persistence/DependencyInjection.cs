using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Catalog;
using FSCM.Application.Features.Complaints;
using FSCM.Application.Features.DeliveryEta;
using FSCM.Application.Features.Deliveries;
using FSCM.Application.Features.EntityQueries;
using FSCM.Application.Features.Identity;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Application.Features.InternalTransfers;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Maps;
using FSCM.Application.Features.MobileSnapshots;
using FSCM.Application.Features.Notifications;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Payments;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.ProductionPlanning;
using FSCM.Application.Features.Retailers;
using FSCM.Application.Features.Refunds;
using FSCM.Application.Features.Quotes;
using FSCM.Application.Features.QrLabels;
using FSCM.Application.Features.Promotions;
using FSCM.Application.Features.Reports;
using FSCM.Application.Features.ShelfLifeDiscounts;
using FSCM.Application.Features.Shipments;
using FSCM.Application.Features.Territory;
using FSCM.Application.Features.TransitTables;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Application.Features.WriteOffs;
using FSCM.Persistence.Complaints;
using FSCM.Persistence.WriteOffs;
using FSCM.Persistence.AllocationRuns;
using FSCM.Persistence.Catalog;
using FSCM.Persistence.DeliveryEta;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.Deliveries;
using FSCM.Persistence.EntityQueries;
using FSCM.Persistence.Identity;
using FSCM.Persistence.Inventory;
using FSCM.Persistence.InventoryLocks;
using FSCM.Persistence.InternalTransfers;
using FSCM.Persistence.Loyalty;
using FSCM.Persistence.Maps;
using FSCM.Persistence.MobileSnapshots;
using FSCM.Persistence.Notifications;
using FSCM.Persistence.Orders;
using FSCM.Persistence.Payments;
using FSCM.Persistence.Picking;
using FSCM.Persistence.ProductionPlanning;
using FSCM.Persistence.Retailers;
using FSCM.Persistence.Refunds;
using FSCM.Persistence.Quotes;
using FSCM.Persistence.QrLabels;
using FSCM.Persistence.Promotions;
using FSCM.Persistence.Reports;
using FSCM.Persistence.Shipments;
using FSCM.Persistence.ShelfLifeDiscounts;
using FSCM.Persistence.Territory;
using FSCM.Persistence.TransitTables;
using FSCM.Persistence.WarehouseConfiguration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.Persistence;

public static class DependencyInjection
{
    public static IServiceCollection AddPersistenceServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("DefaultConnection");

        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            services.AddDbContext<AppDbContext>(options =>
            {
                options.UseNpgsql(
                    connectionString,
                    postgresOptions => postgresOptions.EnableRetryOnFailure());
            });
        }

        services.AddSingleton<FSCM.Persistence.WarehouseWork.ProductionSupplyCache>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.IProductionSupplyVersion, FSCM.Persistence.WarehouseWork.ProductionSupplyVersion>();
        services.AddHttpClient<FSCM.Persistence.WarehouseWork.IFactoryGateway, FSCM.Persistence.WarehouseWork.FactoryHttpGateway>((sp, http) => {
            var settings = sp.GetRequiredService<IConfiguration>();
            http.BaseAddress = new Uri(settings["Traceability:BaseUrl"] ?? "http://localhost:5250/");
            http.Timeout = TimeSpan.FromSeconds(20);
            var apiKey = settings["Traceability:ApiKey"];
            if (!string.IsNullOrWhiteSpace(apiKey)) http.DefaultRequestHeaders.Add("X-Traceability-Key", apiKey);
        });
        services.AddScoped<FSCM.Persistence.WarehouseWork.FactoryReceiptSyncDispatcher>();

        services.AddScoped<IEntityQueryService, EntityQueryService>();
        services.AddScoped<IRealTimeAllocationStore, RealTimeAllocationStore>();
        services.AddScoped<ICatalogStore, CatalogStore>();
        services.AddScoped<IDeliveryStore, DeliveryStore>();
        services.AddScoped<IShipmentStore, ShipmentStore>();
        services.AddScoped<IShipmentDispatchReadStore, ShipmentDispatchReadStore>();
        services.AddScoped<IReportStore, ReportStore>();
        services.AddScoped<MonthlySalesKpiStore>();
        services.AddScoped<IBusinessReportStore, BusinessReportStore>();
        services.AddScoped<IWarehouseLogisticsReportStore, WarehouseLogisticsReportStore>();
        services.AddScoped<ProductionVarianceReportStore>();
        services.AddScoped<FSCM.Application.Features.Dashboard.IDashboardStore, FSCM.Persistence.Dashboard.DashboardStore>();
        services.AddScoped<IIdentityStore, IdentityStore>();
        services.AddScoped<FSCM.Application.Features.Roles.IRoleStore, FSCM.Persistence.Roles.RoleStore>();
        services.AddScoped<IRetailerActivationStore, RetailerActivationStore>();
        services.AddScoped<IInventoryStore, InventoryStore>();
        services.AddScoped<IInventoryLifecycleStore, InventoryStore>();
        services.AddScoped<IBatchExpiryStore, InventoryStore>();
        services.AddScoped<IInventoryOutboxStore, InventoryOutboxStore>();
        services.AddScoped<IInventoryLockStore, InventoryLockStore>();
        services.AddScoped<IInventoryAllocationRecovery, InventoryAllocationRecovery>();
        services.AddScoped<ILoyaltyStore, LoyaltyStore>();
        services.AddScoped<IRewardStore, RewardStore>();
        services.AddScoped<IRedemptionStore, RedemptionStore>();
        services.AddScoped<IComplaintStore, ComplaintStore>();
        services.AddScoped<IWriteOffStore, WriteOffStore>();
        services.AddScoped<IRedemptionWorkflowStore, RedemptionStore>();
        services.AddScoped<ILoyaltyCardStore, LoyaltyCardStore>();
        services.AddScoped<ILoyaltyAccrualStore, LoyaltyAccrualStore>();
        services.AddScoped<IOrderCompletionStore, OrderCompletionStore>();
        services.AddScoped<IMapStore, MapStore>();
        services.AddScoped<IMobileSnapshotStore, MobileSnapshotStore>();
        services.AddScoped<INotificationStore, NotificationStore>();
        services.AddScoped<IOrderNotificationStore, OrderNotificationStore>();
        services.AddScoped<IOrderStore, OrderStore>();
        services.AddScoped<FSCM.Persistence.DeliveryWaves.DeliveryPlanningStore>();
        services.AddScoped<FSCM.Persistence.DeliveryWaves.DeliveryQuotePricing>();
        services.AddScoped<FSCM.Application.Features.DeliveryWaves.IDeliveryPreparationService, FSCM.Persistence.DeliveryWaves.DeliveryPreparationService>();
        services.AddScoped<FSCM.Application.Features.DeliveryWaves.IDeliveryPlanningCoordinator>(sp =>
            sp.GetRequiredService<FSCM.Persistence.DeliveryWaves.DeliveryPlanningStore>());
        services.AddScoped<FSCM.Application.Features.DeliveryWaves.IDeliveryPlanCapture>(sp =>
            sp.GetRequiredService<FSCM.Persistence.DeliveryWaves.DeliveryPlanningStore>());
        services.AddScoped<IOrderReleaseStore, OrderReleaseStore>();
        services.AddScoped<IOrderDeadlineStore, OrderDeadlineStore>();
        services.AddScoped<IPurchaseOrderGateStore, PurchaseOrderGateStore>();
        services.AddScoped<IPaymentStore, PaymentStore>();
        services.AddScoped<IRetailerReceivableStore, RetailerReceivableStore>();
        services.AddScoped<IRetailerDebtPayOsStore, RetailerDebtPayOsStore>();
        services.AddScoped<IPayOsLinkLifetimeSource, PayOsLinkLifetimeSource>();
        services.AddScoped<IPickingStore, PickingStore>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.WarehouseWorkService>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.FactoryTraceabilityService>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.FactoryQrInventoryService>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.ProductionRecallService>();
        services.AddScoped<FSCM.Persistence.WarehouseWork.ReplenishmentService>();
        services.AddScoped<IProductionDemandReader, ProductionDemandReader>();
        services.Configure<ProductionPlanningOptions>(configuration.GetSection("ProductionPlanning"));
        services.AddScoped<ProductionPlanService>();
        services.AddScoped<IQrLabelStore, QrLabelStore>();
        services.AddScoped<IPromotionStore, PromotionStore>();
        services.AddScoped<IRetailerStore, RetailerStore>();
        services.AddScoped<IRefundStore, RefundStore>();
        services.AddScoped<IQuoteStore, QuoteStore>();
        services.AddScoped<IPurchaseOrderBatches, PurchaseOrderBatchStore>();
        services.AddScoped<ITerritoryStore, TerritoryStore>();
        services.AddScoped<IShelfLifeDiscountStore, ShelfLifeDiscountStore>();
        services.AddScoped<ITransitTableStore, TransitTableStore>();
        services.AddScoped<IDeliveryEtaStore, DeliveryEtaStore>();
        services.AddScoped<IWarehouseConfigurationStore, WarehouseConfigurationStore>();

        return services;
    }
}
