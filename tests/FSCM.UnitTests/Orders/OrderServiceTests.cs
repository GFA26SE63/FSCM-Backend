using FSCM.Application.Features.AllocationRuns;
using FSCM.Application.Features.Loyalty;
using FSCM.Application.Features.Inventory;
using FSCM.Application.Features.Orders;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.WarehouseConfiguration;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Domain.Allocation;
using DomainAllocation = FSCM.Domain.Entities.Allocation;

namespace FSCM.UnitTests.Orders;

public sealed class OrderServiceTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Shortage_revision_keeps_order_identity_original_key_and_loyalty_and_replays(bool retailer)
    {
        var f = new Fixture();
        var actor = f.SalesUserId;
        if (retailer) f.Store.Retailer.UserAccountId = actor;
        var created = await f.CreateAsync(10);
        var order = Assert.Single(f.Store.Orders);
        order.Status = OrderStatuses.OutOfStock;
        var originalKey = order.ClientOrderKey;
        var captured = Assert.Single(f.Store.Audits).NewValues;
        var data = f.Request(6) with { ClientOrderKey = Guid.NewGuid() };
        var role = retailer ? SystemRoles.Retailer : SystemRoles.Sales;
        var changed = await f.Service.ReviseShortageAsync(created.Id, created.Version, data, actor, role, default);
        Assert.Equal(created.Id, changed.Id);
        Assert.Equal(created.OrderCode, changed.OrderCode);
        Assert.Equal(originalKey, order.ClientOrderKey);
        Assert.Equal(f.Request(10).RequestedDeliveryDate, order.RequestedDeliveryDate);
        Assert.Equal(f.Request(10).Note, order.Note);
        Assert.Equal(6, Assert.Single(f.Store.Lines).OrderedQuantity);
        Assert.Equal(captured, f.Store.Audits.Single(x => x.Action == "OrderCaptured").NewValues);
        await f.Service.ReviseShortageAsync(created.Id, created.Version, data, actor, role, default);
        Assert.Single(f.Store.Audits, x => x.Action == "OrderShortageRevised");
        Assert.Single(f.Store.Orders);
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.ReviseShortageAsync(created.Id, created.Version + 1, data, actor, role, default))).Code);
        var error = await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.ReviseShortageAsync(created.Id, created.Version, data with { Lines = [new(f.Store.Product.Id, 5)] }, actor, role, default));
        Assert.Equal("conflict", error.Code);
    }

    [Fact]
    public async Task Shortage_revision_rejects_wrong_owner_stale_version_and_quoted_order()
    {
        var f = new Fixture();
        var created = await f.CreateAsync(10);
        var order = Assert.Single(f.Store.Orders);
        order.Status = OrderStatuses.OutOfStock;
        var data = f.Request(6) with { ClientOrderKey = Guid.NewGuid() };
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.ReviseShortageAsync(created.Id, created.Version, data, Guid.NewGuid(), SystemRoles.Sales, default))).Code);
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.ReviseShortageAsync(created.Id, created.Version + 1, data, f.SalesUserId, SystemRoles.Sales, default))).Code);
        order.Status = OrderStatuses.Quoted;
        Assert.Equal("conflict", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.ReviseShortageAsync(created.Id, created.Version, data, f.SalesUserId, SystemRoles.Sales, default))).Code);
        Assert.Equal(10, Assert.Single(f.Store.Lines).OrderedQuantity);
    }

    [Fact]
    public async Task Retailer_offline_submission_uses_linked_store_and_preserves_retailer_scope()
    {
        var f = new Fixture();
        var actor = Guid.NewGuid();
        f.Store.Retailer.UserAccountId = actor;
        var request = f.OfflineRequest(10, 900m);
        var created = await f.Service.SubmitOfflineAsync(request, actor, default, SystemRoles.Retailer);
        var replay = await f.Service.SubmitOfflineAsync(request, actor, default, SystemRoles.Retailer);
        Assert.Equal(created.Id, replay.Id);
        Assert.Single(f.Store.Orders);
        Assert.Equal("forbidden", (await Assert.ThrowsAsync<OrderOperationException>(() =>
            f.Service.SubmitOfflineAsync(request with { ClientOrderKey = Guid.NewGuid(), RetailerId = Guid.NewGuid() }, actor, default, SystemRoles.Retailer))).Code);
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Replaying_a_captured_order_resumes_allocation_without_duplicate_SO(bool offline)
    {
        var allocator = new InterruptOnceAllocator();
        var fixture = new Fixture(allocator: allocator);
        if (offline)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.SubmitOfflineAsync(10, 900m));
            var result = await fixture.SubmitOfflineAsync(10, 900m);
            Assert.Equal(fixture.Store.Orders.Single().Id, result.Id);
        }
        else
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.CreateAsync(10));
            var result = await fixture.CreateAsync(10);
            Assert.Equal(fixture.Store.Orders.Single().Id, result.Id);
        }
        Assert.Equal(2, allocator.Calls);
        Assert.Single(fixture.Store.Orders);
    }

    private sealed class InterruptOnceAllocator : IRealTimeAllocationService
    {
        public int Calls { get; private set; }
        public Task AllocateAsync(Guid id, Guid actor, CancellationToken ct)
        {
            if (++Calls == 1) throw new InvalidOperationException("Simulated failure after SO commit");
            return Task.CompletedTask;
        }
    }

    private sealed class StubAvailabilityPolicy(IOrderStore store) : AllocationPolicyService(null!, null!)
    {
        public override Task<AllocationWeights> WeightsAsync(CancellationToken ct) => Task.FromResult(new AllocationWeights());
        public override async Task<BatchCandidate[]> CandidatesAsync(Guid retailerId,
            IReadOnlyCollection<RealTimeInventoryCandidate> positions, DateTimeOffset at, CancellationToken ct)
        {
            var location = await store.FindRetailerLocationAsync(retailerId, ct);
            return positions.Select(p => new BatchCandidate(p.Batch.Id, p.Batch.BatchCode, p.Warehouse.Id, p.Warehouse.Code,
                new DateTimeOffset(p.Batch.ExpirationDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero), p.IssuableQuantity,
                location is null || Math.Abs(location.Latitude - (p.WarehouseLatitude ?? 0)) > .1m ? 25000 : 5000,
                at.AddDays(1), DateOnly.FromDateTime(at.AddDays(1).UtcDateTime))).ToArray();
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 10, 14, 3, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Capture_freezes_loyalty_candidates_once_for_online_and_offline_replays(bool offline)
    {
        var f = new Fixture();
        var original = new LoyaltyProgram { Id = Guid.NewGuid(), Code = "LP-001", SpendAmountPerPoint = 100m };
        f.Store.LoyaltyPrograms.Add(original);
        if (offline) await f.SubmitOfflineAsync(10, 900m); else await f.CreateAsync(10);
        var order = Assert.Single(f.Store.Orders);
        var json = Assert.Single(f.Store.Audits).NewValues;
        var captured = OrderLoyaltyEligibility.Read(json, order.RetailerId, order.ServerReceivedAt)!;
        Assert.Equal(Now, captured.CapturedAt);
        Assert.Equal(100m, Assert.Single(captured.Programs).SpendAmountPerPoint);
        original.SpendAmountPerPoint = 5m;
        f.Store.LoyaltyPrograms.Clear();
        if (offline) await f.SubmitOfflineAsync(10, 900m); else await f.CreateAsync(10);
        Assert.Single(f.Store.Audits);
        Assert.Equal(json, f.Store.Audits[0].NewValues);
        Assert.Equal(10m, LoyaltyProgramSelection.PointsFor(1_000, captured.BestForAmount(1_000)!.SpendAmountPerPoint));
    }

    [Fact]
    public async Task Price_contract_separates_quantity_promotion_from_final_shelf_life_discount()
    {
        var captured = await new Fixture().CreateAsync(quantity: 10);
        Assert.Null(captured.OfficialAmount);
        Assert.Null(Assert.Single(captured.Lines).OfficialNetAmount);
        var pricedLine = Assert.Single(captured.Lines) with
        {
            DiscountAmount = 145m, NetAmount = 855m, FinalPricePendingAllocation = false
        };
        var priced = captured with
        {
            FinalAmount = 855m, DiscountAmount = 145m,
            FinalPricePendingAllocation = false, Lines = [pricedLine]
        };
        Assert.Equal(100m, pricedLine.OrdinaryPromotionDiscountAmount);
        Assert.Equal(900m, pricedLine.IndicativeNetAmount);
        Assert.Equal(855m, pricedLine.OfficialNetAmount);
        Assert.Equal(900m, priced.IndicativeAmount);
        Assert.Equal(855m, priced.OfficialAmount);
        Assert.Equal(0m, (pricedLine with { OrdinaryPromotion = null }).OrdinaryPromotionDiscountAmount);
    }

    [Fact]
    public async Task Availability_preserves_each_warehouse_and_does_not_subtract_a_safety_buffer()
    {
        var f = new Fixture();
        f.Store.Balance.AvailableQuantity = 10;
        var second = new Warehouse { Id = Guid.NewGuid(), Code = "WH-Q7", Name = "Kho Quận 7", IsActive = true };
        var batch = new Batch { Id = Guid.NewGuid(), WarehouseId = second.Id, ProductId = f.Store.Product.Id,
            BatchCode = "WH-Q7-DEMO", ExpirationDate = f.Store.Batch.ExpirationDate };
        f.Store.AdditionalCandidates.Add(new(batch, new InventoryBalance { AvailableQuantity = 80 }, second, 10.802m,106.743m,5));
        var service = new OrderAvailabilityService(f.Store,f.Service,new StubAvailabilityPolicy(f.Store),new FixedTimeProvider(Now));
        var result = await service.CheckAsync(f.Store.Retailer.Id,[f.Store.Product.Id],f.SalesUserId,SystemRoles.Sales,default);
        var product = Assert.Single(result.Items);
        Assert.Equal(85m,product.EligibleQuantity);
        Assert.Equal(10m,product.Warehouses.Single(w=>w.WarehouseCode=="WH-TD").EligibleQuantity);
        Assert.Equal(75m,product.Warehouses.Single(w=>w.WarehouseCode=="WH-Q7").EligibleQuantity);
        Assert.Equal(2,product.Warehouses.Count);
        Assert.Empty(f.Store.Orders);
        Assert.Equal(0m,f.Store.Balance.ReservedQuantity);
    }

    [Fact]
    public async Task Retailer_availability_returns_only_the_eligible_total()
    {
        var fixture = new Fixture();
        fixture.Store.Retailer.UserAccountId = fixture.SalesUserId;
        var service = new OrderAvailabilityService(fixture.Store, fixture.Service,
            new StubAvailabilityPolicy(fixture.Store), new FixedTimeProvider(Now));
        var result = await service.CheckAsync(fixture.Store.Retailer.Id,
            [fixture.Store.Product.Id], fixture.SalesUserId, SystemRoles.Retailer, default);
        var item = Assert.Single(result.Items);
        Assert.Equal(50m, item.EligibleQuantity);
        Assert.Empty(item.Warehouses);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
    }

    [Theory]
    [InlineData(2, 0, 0)]
    [InlineData(30, 0, 50)]
    [InlineData(30, 20, 30)]
    [InlineData(30, 60, 0)]
    public async Task Availability_uses_delivery_mlor_and_locked_stock_without_reserving(
        int daysUntilExpiry, int lockedQuantity, int expected)
    {
        var fixture = new Fixture();
        fixture.Store.Batch.ExpirationDate = DateOnly.FromDateTime(Now.AddDays(daysUntilExpiry).UtcDateTime);
        fixture.Store.ActiveLockedQuantity = lockedQuantity;
        var service = new OrderAvailabilityService(fixture.Store, fixture.Service,
            new StubAvailabilityPolicy(fixture.Store), new FixedTimeProvider(Now));
        var result = await service.CheckAsync(fixture.Store.Retailer.Id,
            [fixture.Store.Product.Id], fixture.SalesUserId, SystemRoles.Sales, default);
        Assert.Equal(expected, Assert.Single(result.Items).EligibleQuantity);
        Assert.Equal(expected, Assert.Single(Assert.Single(result.Items).Warehouses).EligibleQuantity);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
        Assert.Empty(fixture.Store.Orders);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    public async Task Availability_excludes_stock_outside_the_store_service_radius(int available)
    {
        var fixture = new Fixture();
        fixture.Store.RetailerLocation.Latitude = 0;
        fixture.Store.Balance.AvailableQuantity = available;
        var service = new OrderAvailabilityService(fixture.Store, fixture.Service,
            new StubAvailabilityPolicy(fixture.Store), new FixedTimeProvider(Now));
        var result = await service.CheckAsync(fixture.Store.Retailer.Id,
            [fixture.Store.Product.Id], fixture.SalesUserId, SystemRoles.Sales, default);
        Assert.Equal(0, Assert.Single(result.Items).EligibleQuantity);
        Assert.Equal("OutsideServiceRadius", Assert.Single(Assert.Single(result.Items).Warehouses).UnavailableReason);
    }

    [Theory]
    [InlineData(false, "MissingMlor")]
    [InlineData(true, "OutsideServiceRadius")]
    public async Task Availability_keeps_warehouse_details_when_mlor_is_missing(bool outside, string reason)
    {
        var fixture = new Fixture();
        fixture.Store.MlorConfigured = false;
        if (outside) fixture.Store.RetailerLocation.Latitude = 0;
        var service = new OrderAvailabilityService(fixture.Store, fixture.Service,
            new StubAvailabilityPolicy(fixture.Store), new FixedTimeProvider(Now));
        var result = await service.CheckAsync(fixture.Store.Retailer.Id,
            [fixture.Store.Product.Id], fixture.SalesUserId, SystemRoles.Sales, default);
        var item = Assert.Single(result.Items);
        var warehouse = Assert.Single(item.Warehouses);
        Assert.Equal(0m, item.EligibleQuantity);
        Assert.Equal(fixture.Store.Warehouse.Id, warehouse.WarehouseId);
        Assert.Equal(fixture.Store.Warehouse.Name, warehouse.WarehouseName);
        Assert.Equal(reason, warehouse.UnavailableReason);
        Assert.NotNull(warehouse.DistanceMeters);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
    }

    [Fact]
    [Trait("Report5Case", "UT-Warehouse Config-UTCID03")]
    public async Task Retailer_creates_own_order_with_promotions_and_replays_without_duplicates()
    {
        var fixture = new Fixture();
        fixture.Store.Retailer.UserAccountId = fixture.SalesUserId;
        var request = fixture.Request(10);
        var responsibleSales = Guid.NewGuid();
        fixture.Store.ResponsibleSalesUserId = responsibleSales;
        var result = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default, SystemRoles.Retailer);
        fixture.Store.ResponsibleSalesUserId = Guid.NewGuid();
        var replay = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default, SystemRoles.Retailer);
        Assert.Equal(responsibleSales, Assert.Single(fixture.Store.Orders).ResponsibleSalesUserIdAtOrder);
        Assert.Equal(result.Id, replay.Id);
        Assert.Equal(100m, result.DiscountAmount);
        Assert.Single(fixture.Store.Orders);
        var maskedMlor = Assert.Single(result.Lines).Mlor;
        Assert.Equal(string.Empty, maskedMlor.SourceScope);
        Assert.Null(maskedMlor.SourceRuleId);
        Assert.Equal(0, maskedMlor.SourceVersion);
        Assert.Equal(0m, maskedMlor.MinimumLifeRatio);
    }

    [Fact]
    public async Task Retailer_cannot_order_or_price_an_unlinked_store_even_with_sales_membership()
    {
        var fixture = new Fixture();
        await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.CreateAsync(fixture.Request(10), fixture.SalesUserId, default, SystemRoles.Retailer));
        await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.EnsurePricingScopeAsync(fixture.Store.Retailer.Id, fixture.SalesUserId, SystemRoles.Retailer, default));
        Assert.Empty(fixture.Store.Orders);
    }

    [Fact]
    public async Task Sales_captures_indicative_order_without_selecting_batch_or_changing_inventory()
    {
        var fixture = new Fixture();

        var result = await fixture.CreateAsync(quantity: 10);

        Assert.Equal(OrderStatuses.Allocating, result.Status);
        Assert.Equal(1_000m, result.SubtotalAmount);
        Assert.Equal(100m, result.DiscountAmount);
        Assert.Equal(900m, result.FinalAmount);
        Assert.True(result.FinalPricePendingAllocation);
        Assert.True(Assert.Single(result.Lines).FinalPricePendingAllocation);
        var line = Assert.Single(result.Lines);
        Assert.Equal("KM-001", line.DiscountSourceCode);
        Assert.Equal("Sku", line.Mlor.SourceScope);
        Assert.Equal(2, line.Mlor.SourceVersion);
        Assert.Equal(0.25m, line.Mlor.MinimumLifeRatio);
        Assert.NotEqual(Guid.Empty, line.ProductPriceId);
        Assert.Equal("Khuyến mãi tháng mười", line.OrdinaryPromotion!.Name);
        Assert.Empty(result.Lines.Single().Allocations);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
        Assert.Equal(50m, fixture.Store.Balance.AvailableQuantity);
        Assert.True(fixture.Store.Orders.Single().FinalPricePendingAllocation);
        Assert.False(Assert.Single(fixture.Store.Promotions).IsServerFinal);
        Assert.Equal("KM-001", fixture.Store.Promotions.Single().PromotionCodeSnapshot);
        Assert.Equal("OrderCaptured", Assert.Single(fixture.Store.Audits).Action);
    }

    [Fact]
    public async Task Order_can_be_loaded_by_code_for_mobile_deep_links()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(quantity: 10);

        var result = await fixture.Service.GetByCodeAsync(
            created.OrderCode.ToLowerInvariant(), fixture.SalesUserId, SystemRoles.Sales, default);

        Assert.Equal(created.Id, result.Id);
        Assert.Equal(created.OrderCode, result.OrderCode);
    }

    [Fact]
    public async Task Credit_order_snapshots_the_approved_retailer_term()
    {
        var fixture = new Fixture();
        var request = fixture.Request(10) with { PaymentMethod = OrderPaymentMethods.Credit };

        var result = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default);
        fixture.Store.Retailer.CreditTermDays = 30;

        Assert.Equal(14, result.CreditTermDays);
        Assert.Equal(14, Assert.Single(fixture.Store.Orders).CreditTermDays);
    }

    [Fact]
    public async Task Credit_order_is_rejected_when_retailer_has_no_approved_term()
    {
        var fixture = new Fixture();
        fixture.Store.Retailer.CreditTermDays = 0;
        var request = fixture.Request(10) with { PaymentMethod = OrderPaymentMethods.Credit };

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.CreateAsync(request, fixture.SalesUserId, default));

        Assert.Equal("conflict", exception.Code);
        Assert.Empty(fixture.Store.Orders);
    }

    [Theory]
    [InlineData("COD")]
    [InlineData("cod")]
    [InlineData("PrepaidCash")]
    [InlineData("Cash")]
    public async Task Cod_and_prepaid_cash_are_not_order_payment_methods(string method)
    {
        // SRS BR-51: only Prepaid (bank transfer) and approved Credit are allowed.
        var fixture = new Fixture();
        var request = fixture.Request(10) with { PaymentMethod = method };

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.CreateAsync(request, fixture.SalesUserId, default));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Orders);
        Assert.False(OrderPaymentMethods.IsSupported(method));
    }

    [Fact]
    public async Task Repeated_client_order_key_returns_original_order_without_inventory_side_effect()
    {
        var fixture = new Fixture();
        var request = fixture.Request(10);

        var first = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default);
        var second = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(fixture.Store.Orders);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
        Assert.Equal(50m, fixture.Store.Balance.AvailableQuantity);
    }

    [Fact]
    public async Task Sales_cannot_create_order_outside_assigned_territory()
    {
        var fixture = new Fixture { TerritoryAllowed = false };

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() => fixture.CreateAsync(10));

        Assert.Equal("forbidden", exception.Code);
        Assert.Empty(fixture.Store.Orders);
    }

    [Fact]
    public async Task Order_capture_accepts_without_checking_current_stock()
    {
        var fixture = new Fixture(physicalQuantity: 5);

        var result = await fixture.CreateAsync(10);

        Assert.Equal(OrderStatuses.Allocating, result.Status);
        Assert.Single(fixture.Store.Orders);
        Assert.Empty(fixture.Store.Allocations);
        Assert.Equal(5m, fixture.Store.Balance.AvailableQuantity);
    }

    [Fact]
    public async Task Report5_NFR01_order_is_enqueued_immediately_with_server_time_and_audit_trace()
    {
        var fixture = new Fixture();
        var request = fixture.Request(10);

        var created = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default);
        var replay = await fixture.Service.CreateAsync(request, fixture.SalesUserId, default);

        var persisted = Assert.Single(fixture.Store.Orders);
        Assert.Equal(OrderStatuses.Allocating, created.Status);
        Assert.Equal(Now, persisted.AcceptedAt);
        Assert.Equal(Now, persisted.CreatedAt);
        Assert.Equal(created.Id, replay.Id);
        Assert.Empty(fixture.Store.Allocations);
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
        var audit = Assert.Single(fixture.Store.Audits);
        Assert.Equal("OrderCaptured", audit.Action);
        Assert.Equal(Now, audit.CreatedAt);
    }

    [Fact]
    public async Task Configured_order_step_is_enforced()
    {
        var fixture = new Fixture();
        fixture.Store.Configurations[BusinessConfigurationKeys.OrderStepCartons] = "5";

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() => fixture.CreateAsync(7));

        Assert.Equal("validation_error", exception.Code);
        Assert.Empty(fixture.Store.Orders);
    }

    // Withdraw remains pre-quote; Sales may also close their own failed shortage allocation.
    [Fact]
    public async Task Sales_can_withdraw_their_own_order_before_allocation_without_inventory_side_effect()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);

        var result = await fixture.Service.CancelAsync(created.Id, created.Version, fixture.SalesUserId,
            SystemRoles.Sales, "Khách hàng đổi kế hoạch", default);

        Assert.Equal(OrderStatuses.Withdrawn, result.Status);
        Assert.Equal(50m, fixture.Store.Balance.AvailableQuantity);
        Assert.Equal(0, fixture.Inventory.ReleaseCalls);
        Assert.Equal(1, fixture.PickingPlan.CancelCalls);
    }

    [Fact]
    public async Task Operator_can_withdraw_an_order_still_awaiting_allocation()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);

        var withdrawn = await fixture.Service.CancelAsync(created.Id, created.Version,
            fixture.OperatorUserId, SystemRoles.Operator, "Retailer đóng cửa", default);

        Assert.Equal(OrderStatuses.Withdrawn, withdrawn.Status);
    }

    [Fact]
    public async Task Withdrawing_twice_is_idempotent()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);
        var withdrawn = await fixture.Service.CancelAsync(created.Id, created.Version,
            fixture.OperatorUserId, SystemRoles.Operator, "Retailer đóng cửa", default);

        var again = await fixture.Service.CancelAsync(withdrawn.Id, withdrawn.Version,
            fixture.OperatorUserId, SystemRoles.Operator, "Retailer đóng cửa", default);

        Assert.Equal(OrderStatuses.Withdrawn, again.Status);
        Assert.Equal(withdrawn.Version, again.Version);
    }

    [Fact]
    public async Task Sales_can_withdraw_their_offline_shortage_order_and_replay_without_duplicate_effects()
    {
        var fixture = new Fixture();
        var created = await fixture.SubmitOfflineAsync(10, 900m);
        var order = Assert.Single(fixture.Store.Orders);
        order.Status = OrderStatuses.OutOfStock;
        var key = order.ClientOrderKey;
        var hash = order.RequestHash;
        var historyBefore = fixture.Store.History.Count;

        var result = await fixture.Service.CancelAsync(created.Id, order.Version, fixture.SalesUserId,
            SystemRoles.Sales, "Không đủ hàng theo yêu cầu", default);
        var replay = await fixture.Service.CancelAsync(created.Id, created.Version, fixture.SalesUserId,
            SystemRoles.Sales, "Không đủ hàng theo yêu cầu", default);

        Assert.Equal(OrderStatuses.Withdrawn, result.Status);
        Assert.Equal(result.Version, replay.Version);
        Assert.Equal("Không đủ hàng theo yêu cầu", order.RejectionReason);
        Assert.Equal(historyBefore + 1, fixture.Store.History.Count);
        Assert.Equal(OrderStatuses.OutOfStock, fixture.Store.History.Last().FromStatus);
        Assert.Equal(50m, fixture.Store.Balance.AvailableQuantity);
        Assert.Equal(0, fixture.Inventory.ReleaseCalls);
        Assert.Equal(1, fixture.PickingPlan.CancelCalls);
        Assert.Equal(key, order.ClientOrderKey);
        Assert.Equal(hash, order.RequestHash);
        var retry = await fixture.SubmitOfflineAsync(10, 900m);
        Assert.Equal(OrderStatuses.Withdrawn, retry.Status);
        Assert.Single(fixture.Store.Orders);
    }

    [Fact]
    public async Task Shortage_withdraw_requires_current_version_and_ownership()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);
        var order = Assert.Single(fixture.Store.Orders);
        order.Status = OrderStatuses.OutOfStock;
        order.Version++;

        var stale = await Assert.ThrowsAsync<OrderOperationException>(() => fixture.Service.CancelAsync(
            created.Id, created.Version, fixture.SalesUserId, SystemRoles.Sales, "Thiếu hàng", default));
        Assert.Equal("conflict", stale.Code);
        var other = await Assert.ThrowsAsync<OrderOperationException>(() => fixture.Service.CancelAsync(
            created.Id, order.Version, Guid.NewGuid(), SystemRoles.Sales, "Thiếu hàng", default));
        Assert.Equal("forbidden", other.Code);
        Assert.Equal(OrderStatuses.OutOfStock, order.Status);
        Assert.Equal(0, fixture.PickingPlan.CancelCalls);
    }

    [Theory]
    [InlineData(OrderStatuses.Quoted)]
    [InlineData(OrderStatuses.PaymentPending)]
    [InlineData(OrderStatuses.Delivering)]
    [InlineData(OrderStatuses.AllocationFailed)]
    [InlineData(OrderStatuses.AllocationConflict)]
    public async Task Shortage_withdraw_does_not_open_cancellation_for_other_states(string status)
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);
        var order = Assert.Single(fixture.Store.Orders);
        order.Status = status;
        await Assert.ThrowsAsync<OrderOperationException>(() => fixture.Service.CancelAsync(
            created.Id, order.Version, fixture.SalesUserId, SystemRoles.Sales, "Hủy", default));
        Assert.Equal(status, order.Status);
        Assert.Equal(0, fixture.PickingPlan.CancelCalls);
    }

    [Fact]
    public async Task Offline_submission_stamps_source_and_server_cutoff_without_touching_stock()
    {
        var fixture = new Fixture();

        var result = await fixture.SubmitOfflineAsync(quantity: 10, estimate: 900m);

        Assert.Equal(OrderSources.Offline, result.Source);
        Assert.Equal(OrderStatuses.Allocating, result.Status);
        Assert.Equal(900m, result.FinalAmount);
        Assert.Equal(900m, result.OfflineEstimatedAmount);
        Assert.False(result.HasOfflineDifference);
        Assert.Equal(Now, result.ServerReceivedAt);
        // Momentary stock is not reserved by capture.
        Assert.Equal(0m, fixture.Store.Balance.ReservedQuantity);
        Assert.Equal(50m, fixture.Store.Balance.AvailableQuantity);
    }

    [Fact]
    public async Task Offline_submission_requires_explicit_confirmation_when_server_price_changed()
    {
        var fixture = new Fixture();

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.SubmitOfflineAsync(quantity: 10, estimate: 1_000m));

        Assert.Equal("conflict", exception.Code);
        var details = Assert.IsType<OfflineConditionConflictResult>(exception.Details);
        Assert.Equal(900m, details.CurrentIndicativeAmount);
        Assert.Empty(fixture.Store.Orders);
    }

    [Fact]
    public async Task Offline_submission_accepts_changed_conditions_only_after_sales_confirmation()
    {
        var fixture = new Fixture();
        var request = fixture.OfflineRequest(10, 1_000m) with { ConfirmConditionChanges = true };

        var result = await fixture.Service.SubmitOfflineAsync(request, fixture.SalesUserId, default);

        Assert.True(result.HasOfflineDifference);
        Assert.Equal(900m, result.FinalAmount);
        Assert.Single(fixture.Store.Orders);
    }

    [Fact]
    public async Task Offline_submission_returns_current_price_and_mlor_line_conditions()
    {
        var fixture = new Fixture();
        var request = fixture.OfflineRequest(10, 900m) with
        {
            SnapshotVersion = "123",
            ExpectedConditions = [new(fixture.Store.Product.Id, 91m, 1, 0.2m)]
        };

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.SubmitOfflineAsync(request, fixture.SalesUserId, default));

        var details = Assert.IsType<OfflineConditionConflictResult>(exception.Details);
        var changed = Assert.Single(details.ChangedLines);
        Assert.Equal(90m, changed.CurrentBaseUnitPrice);
        Assert.Equal(2, changed.CurrentMlorVersion);
        Assert.Equal(0.25m, changed.CurrentMlorRatio);
        Assert.Empty(fixture.Store.Orders);
    }

    [Fact]
    public async Task Offline_resubmission_with_same_client_key_is_idempotent()
    {
        var fixture = new Fixture();
        var request = fixture.OfflineRequest(10, 900m);

        var first = await fixture.Service.SubmitOfflineAsync(request, fixture.SalesUserId, default);
        var second = await fixture.Service.SubmitOfflineAsync(request, fixture.SalesUserId, default);

        Assert.Equal(first.Id, second.Id);
        Assert.Single(fixture.Store.Orders);
    }

    [Fact]
    public async Task Allocation_read_preserves_each_batch_price_and_warehouse_progress()
    {
        var fixture = new Fixture();
        var created = await fixture.CreateAsync(10);
        var line = Assert.Single(fixture.Store.Lines);
        var secondBatchId = Guid.NewGuid();
        fixture.Store.ReadContext = new OrderAllocationReadContext(
            Guid.NewGuid(), "RUN-20261020", AllocationRunStatuses.Approved,
            AllocationRunOrderStatuses.Fulfilled, null, Guid.NewGuid(), 3,
            AllocationPlanVersionStatuses.Approved, Now,
            [
                Fragment(line.Id, fixture.Store.Batch.Id, fixture.Store.Warehouse.Id, 4m, 80m, 320m, 1),
                Fragment(line.Id, secondBatchId, fixture.Store.Warehouse.Id, 6m, 70m, 420m, 2)
            ],
            [new(fixture.Store.Warehouse.Id, fixture.Store.Warehouse.Code, Guid.NewGuid(), "PK-001",
                "Completed", Guid.NewGuid(), "SHP-001", "Delivering", 10m, 10m, 0m)]);

        var result = await fixture.Service.GetAsync(created.Id, fixture.SalesUserId, SystemRoles.Sales, default);

        Assert.Equal("RUN-20261020", result.AllocationRunCode);
        // The order is still Allocating (it has not reached Quoted), so the state follows its status.
        Assert.Equal("Allocating", result.AllocationState);
        var fragments = Assert.Single(result.Lines).AllocationFragments.OrderBy(item => item.Sequence).ToArray();
        Assert.Equal([80m, 70m], fragments.Select(item => item.FinalUnitPrice));
        Assert.Equal([320m, 420m], fragments.Select(item => item.NetAmount));
        Assert.Equal("SHP-001", Assert.Single(result.WarehouseProgress).ShipmentCode);
    }

    private static OrderAllocationFragmentView Fragment(
        Guid lineId, Guid batchId, Guid warehouseId, decimal quantity,
        decimal finalUnitPrice, decimal netAmount, int sequence) => new(
        Guid.NewGuid(), Guid.NewGuid(), lineId, batchId, $"BATCH-{sequence}", new DateOnly(2026, 11, 30),
        warehouseId, "WH-TD", quantity, sequence, 0.9m, 1000m, Now.AddHours(8), 500m,
        100m, 90m, 60m, Guid.NewGuid(), "Sku", "SKU001", 4,
        "Percentage", 10m, 10m, finalUnitPrice, netAmount, "Giảm giá theo hạn sử dụng");

    private sealed class Fixture
    {
        public Guid SalesUserId { get; } = Guid.NewGuid();
        public Guid OperatorUserId { get; } = Guid.NewGuid();
        public FakeStore Store { get; }
        public FakeInventoryLifecycle Inventory { get; }
        public FakePickingPlan PickingPlan { get; }
        public OrderService Service { get; }
        public bool TerritoryAllowed { get => Store.TerritoryAllowed; set => Store.TerritoryAllowed = value; }

        public FakeOrderReleaseStore Release { get; }

        public Fixture(decimal physicalQuantity = 50, IRealTimeAllocationService? allocator = null)
        {
            Store = new FakeStore(SalesUserId, physicalQuantity);
            Inventory = new FakeInventoryLifecycle(Store);
            PickingPlan = new FakePickingPlan();
            Release = new FakeOrderReleaseStore();
            // Releasing what a run holds is covered by OrderReleaseServiceTests; here the fake
            // holds nothing, so cancelling reports zero released and these tests stay about the
            // order's own state machine.
            Service = new OrderService(Store, new FakePricing(), Inventory, PickingPlan,
                new OrderReleaseService(Release, new FixedTimeProvider(Now)), new FixedTimeProvider(Now), allocator);
        }

        public CreateAssistedOrderData Request(int quantity) => new(
            Guid.Parse("10000000-0000-0000-0000-000000000001"),
            Store.Retailer.Id,
            OrderPaymentMethods.Credit,
            new DateOnly(2026, 10, 20),
            null,
            "Giao trong giờ hành chính",
            [new CreateOrderLineData(Store.Product.Id, quantity)]);

        public Task<OrderDetailResult> CreateAsync(int quantity) =>
            Service.CreateAsync(Request(quantity), SalesUserId, default);

        public SubmitOfflineOrderData OfflineRequest(int quantity, decimal estimate) => new(
            Guid.Parse("10000000-0000-0000-0000-000000000002"),
            Store.Retailer.Id,
            OrderPaymentMethods.Credit,
            new DateOnly(2026, 10, 20),
            null,
            "Đơn nháp offline",
            estimate,
            [new CreateOrderLineData(Store.Product.Id, quantity)],
            "123",
            false,
            [new OfflineExpectedConditionData(Store.Product.Id, 90m, 2, 0.25m)]);

        public Task<OrderDetailResult> SubmitOfflineAsync(int quantity, decimal estimate) =>
            Service.SubmitOfflineAsync(OfflineRequest(quantity, estimate), SalesUserId, default);
    }

    private sealed class FakePickingPlan : IPickingPlanService
    {
        public int Calls { get; private set; }
        public int CancelCalls { get; private set; }

        public Task CreateForApprovedOrderAsync(
            OrderView order, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.CompletedTask;
        }

        public Task CancelForOrderAsync(
            Guid orderId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            CancelCalls++;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeStore : IOrderStore
    {
        private readonly Guid salesUserId;
        public Retailer Retailer { get; }
        public Product Product { get; }
        public Warehouse Warehouse { get; }
        public Batch Batch { get; }
        public InventoryBalance Balance { get; }
        public MapLocation RetailerLocation { get; }
        public bool TerritoryAllowed { get; set; } = true;
        public List<OrderInventoryCandidate> AdditionalCandidates { get; } = [];
        public decimal ActiveLockedQuantity { get; set; }
        public bool MlorConfigured { get; set; } = true;
        public Dictionary<string, string> Configurations { get; } = new(StringComparer.Ordinal)
        {
            [BusinessConfigurationKeys.AllocationWeights] = "{\"expiry\":0.5,\"distance\":0.3,\"coverage\":0.2}",
            [BusinessConfigurationKeys.ServiceRadiusMeters] = "20000",
            [BusinessConfigurationKeys.DefaultMlorRatio] = "0.25",
            [BusinessConfigurationKeys.OrderBufferStockCartons] = "0",
            [BusinessConfigurationKeys.OrderStepCartons] = "1"
        };
        public List<SalesOrder> Orders { get; } = [];
        public List<SalesOrderLine> Lines { get; } = [];
        public List<DomainAllocation> Allocations { get; } = [];
        public List<OrderPromotion> Promotions { get; } = [];
        public List<OrderStatusHistory> History { get; } = [];
        public List<AuditLog> Audits { get; } = [];
        public List<LoyaltyProgram> LoyaltyPrograms { get; } = [];
        public Task<IReadOnlyCollection<LoyaltyProgram>> ListEligibleLoyaltyProgramsAsync(Guid retailerId, DateTimeOffset at, CancellationToken ct) =>
            Task.FromResult<IReadOnlyCollection<LoyaltyProgram>>(LoyaltyPrograms.ToArray());
        public OrderAllocationReadContext? ReadContext { get; set; }

        public FakeStore(Guid salesUserId, decimal physicalQuantity)
        {
            this.salesUserId = salesUserId;
            Retailer = new Retailer
            {
                Id = Guid.NewGuid(),
                Code = "10004127",
                Name = "Cửa hàng An Phú",
                Address = "Thành phố Hồ Chí Minh",
                Status = "Active",
                CreditTermDays = 14
            };
            Product = new Product
            {
                Id = Guid.NewGuid(),
                Sku = "SKU001",
                Name = "Sữa tươi 1 lít",
                Status = ProductStatuses.Published,
                ShelfLifeHours = 720
            };
            Warehouse = new Warehouse { Id = Guid.NewGuid(), Code = "WH-TD", Name = "Kho vùng Thủ Đức", IsActive = true };
            Batch = new Batch
            {
                Id = Guid.NewGuid(),
                WarehouseId = Warehouse.Id,
                ProductId = Product.Id,
                BatchCode = "WH-TD-SKU001-30112026",
                ExpirationDate = new DateOnly(2026, 11, 30),
                Quantity = physicalQuantity
            };
            Balance = new InventoryBalance
            {
                Id = Guid.NewGuid(),
                BatchId = Batch.Id,
                PhysicalQuantity = physicalQuantity,
                AvailableQuantity = physicalQuantity
            };
            RetailerLocation = new MapLocation
            {
                Id = Guid.NewGuid(),
                RetailerId = Retailer.Id,
                Latitude = 10.802m,
                Longitude = 106.743m
            };
        }

        public Task<SalesOrder?> FindByClientOrderKeyAsync(Guid clientOrderKey, CancellationToken cancellationToken) =>
            Task.FromResult(Orders.SingleOrDefault(item => item.ClientOrderKey == clientOrderKey));
        public Guid? ResponsibleSalesUserId { get; set; }

        public Task<OrderRetailerContext?> FindLinkedRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<OrderRetailerContext?>(Retailer.UserAccountId == userId && retailerId == Retailer.Id
                ? new(Retailer, Guid.Parse("20000000-0000-0000-0000-000000000001"), ResponsibleSalesUserId) : null);
        public Task<OrderRetailerContext?> FindRetailerContextAsync(Guid userId, Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<OrderRetailerContext?>(TerritoryAllowed && userId == salesUserId && retailerId == Retailer.Id
                ? new(Retailer, Guid.Parse("20000000-0000-0000-0000-000000000001")) : null);
        public Task<Product?> FindPublishedProductAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<Product?>(productId == Product.Id ? Product : null);
        public Task<IReadOnlyCollection<OrderInventoryCandidate>> ListCandidatesAsync(Guid productId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<OrderInventoryCandidate>>(
                [new(Batch, Balance, Warehouse, 10.802m, 106.743m, ActiveLockedQuantity), .. AdditionalCandidates]);
        public Task<MapLocation?> FindRetailerLocationAsync(Guid retailerId, CancellationToken cancellationToken) =>
            Task.FromResult<MapLocation?>(retailerId == Retailer.Id ? RetailerLocation : null);
        public Task<OrderMlorSnapshot?> ResolveMlorAsync(
            Guid retailerId, Guid productId, DateTimeOffset at, CancellationToken cancellationToken) =>
            Task.FromResult<OrderMlorSnapshot?>(MlorConfigured ? new(
                "Sku", Guid.Parse("30000000-0000-0000-0000-000000000001"), 2,
                null, 0.25m, null, at) : null);
        public Task<string?> FindConfigurationAsync(string key, CancellationToken cancellationToken) =>
            Task.FromResult(Configurations.GetValueOrDefault(key));
        public Task<string> NextOrderCodeAsync(CancellationToken cancellationToken) => Task.FromResult("DH-001030");
        public Task<OrderView?> FindAsync(Guid orderId, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(ToView(Orders.SingleOrDefault(item => item.Id == orderId)));
        public Task<OrderView?> FindByCodeAsync(string orderCode, bool forUpdate, CancellationToken cancellationToken) =>
            Task.FromResult(ToView(Orders.SingleOrDefault(item => item.OrderCode == orderCode)));
        public Task<(IReadOnlyCollection<OrderView> Items, int TotalCount)> ListAsync(
            Guid actorUserId, string actorRole, OrderListQuery query, CancellationToken cancellationToken)
        {
            var items = Orders.Where(item => !query.CreatedByMe || item.CreatedByUserId == actorUserId)
                .Select(item => ToView(item)!).ToArray();
            return Task.FromResult<(IReadOnlyCollection<OrderView>, int)>((items, items.Length));
        }
        public Task<bool> CanViewAsync(OrderView order, Guid actorUserId, string actorRole, CancellationToken cancellationToken) =>
            Task.FromResult(actorRole is SystemRoles.Admin or SystemRoles.Operator || order.Order.CreatedByUserId == actorUserId);
        public void AddOrder(SalesOrder order) => Orders.Add(order);
        public void AddLine(SalesOrderLine line) => Lines.Add(line);
        public void AddAllocation(DomainAllocation allocation) => Allocations.Add(allocation);
        public void AddPromotion(OrderPromotion promotion) => Promotions.Add(promotion);
        public void AddHistory(OrderStatusHistory history) => History.Add(history);
        public void AddAuditLog(AuditLog auditLog) => Audits.Add(auditLog);
        public Task<AuditLog?> FindShortageRevisionAsync(Guid id, Guid key, CancellationToken ct) =>
            Task.FromResult(Audits.SingleOrDefault(x => x.EntityId == id && x.Action == "OrderShortageRevised" && x.Reason == "shortage:" + key.ToString("N")));
        public Task ReplaceUnallocatedLinesAsync(Guid id, CancellationToken ct)
        {
            var ids = Lines.Where(x => x.SalesOrderId == id).Select(x => x.Id).ToHashSet();
            Promotions.RemoveAll(x => ids.Contains(x.SalesOrderLineId));
            Lines.RemoveAll(x => x.SalesOrderId == id);
            return Task.CompletedTask;
        }
        public Task SaveChangesAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ExecuteInTransactionAsync(
            Func<CancellationToken, Task> operation,
            CancellationToken cancellationToken) => operation(cancellationToken);
        public void ClearTracking() { }

        private OrderView? ToView(SalesOrder? order)
        {
            if (order is null) return null;
            var lines = Lines.Where(item => item.SalesOrderId == order.Id)
                .Select(line => new OrderLineView(line,
                    Allocations.Where(item => item.SalesOrderLineId == line.Id).ToArray(),
                    Promotions.SingleOrDefault(item => item.SalesOrderLineId == line.Id))).ToArray();
            return new OrderView(order, lines, History.Where(item => item.SalesOrderId == order.Id).ToArray(), [],
                new Dictionary<Guid, string> { [Batch.Id] = Batch.BatchCode },
                new Dictionary<Guid, string> { [Warehouse.Id] = Warehouse.Code },
                new Dictionary<Guid, int> { [Batch.Id] = Balance.Version })
            {
                AllocationContext = ReadContext
            };
        }
    }

    private sealed class FakePricing : IOrderPricingService
    {
        public Task<OrderPriceSnapshot> CalculateAsync(Guid productId, int quantity,
            Guid retailerId, DateTimeOffset pricedAt, CancellationToken cancellationToken)
        {
            var gross = quantity * 100m;
            return Task.FromResult(new OrderPriceSnapshot(100m, gross, 10m, gross * 0.1m,
                gross * 0.9m, Guid.Parse("50000000-0000-0000-0000-000000000001"),
                Now.AddDays(-30), null, Guid.NewGuid(), "Campaign", "KM-001",
                "Khuyến mãi tháng mười", 5m, Now.AddDays(-1), Now.AddDays(10)));
        }
    }

    private sealed class FakeInventoryLifecycle(FakeStore store) : IInventoryLifecycleService
    {
        public int ReserveCalls { get; private set; }
        public int ReleaseCalls { get; private set; }

        public Task<InventoryLifecycleResult> ReserveAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)
        {
            ReserveCalls++;
            var allocation = store.Allocations.Single(item => item.Id == allocationId);
            store.Balance.ReservedQuantity += allocation.AllocatedQuantity;
            store.Balance.AvailableQuantity = store.Balance.PhysicalQuantity - store.Balance.ReservedQuantity;
            store.Balance.Version++;
            allocation.Status = AllocationInventoryStatuses.Reserved;
            return Task.FromResult(Result(allocation));
        }

        public Task<InventoryLifecycleResult> ReleaseAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken)
        {
            ReleaseCalls++;
            var allocation = store.Allocations.Single(item => item.Id == allocationId);
            if (allocation.Status == AllocationInventoryStatuses.Reserved)
            {
                store.Balance.ReservedQuantity -= allocation.AllocatedQuantity;
                store.Balance.AvailableQuantity = store.Balance.PhysicalQuantity - store.Balance.ReservedQuantity;
                store.Balance.Version++;
            }
            allocation.Status = AllocationInventoryStatuses.Released;
            return Task.FromResult(Result(allocation));
        }

        public Task<InventoryLifecycleResult> IssueAsync(Guid allocationId, Guid actorUserId, int expectedVersion, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        private InventoryLifecycleResult Result(DomainAllocation allocation) => new(
            allocation.Id, allocation.BatchId, allocation.WarehouseId, allocation.AllocatedQuantity,
            allocation.Status, store.Balance.PhysicalQuantity, store.Balance.ReservedQuantity,
            store.Balance.AvailableQuantity, store.Balance.Version);
    }

    [Fact]
    [Trait("Report5Case", "UT-Allocation Run Planning-UTCID03")]
    public async Task Unknown_allocation_retry_target_is_not_found_without_creating_side_effects()
    {
        var fixture = new Fixture();
        var orderCount = fixture.Store.Orders.Count;
        var allocationCount = fixture.Store.Allocations.Count;
        var historyCount = fixture.Store.History.Count;
        var physicalBefore = fixture.Store.Balance.PhysicalQuantity;
        var reservedBefore = fixture.Store.Balance.ReservedQuantity;

        var exception = await Assert.ThrowsAsync<OrderOperationException>(() =>
            fixture.Service.RetryAllocationAsync(Guid.NewGuid(), 1, fixture.SalesUserId,
                SystemRoles.Sales, default));

        Assert.Equal("not_found", exception.Code);
        Assert.Equal(orderCount, fixture.Store.Orders.Count);
        Assert.Equal(allocationCount, fixture.Store.Allocations.Count);
        Assert.Equal(historyCount, fixture.Store.History.Count);
        Assert.Equal(physicalBefore, fixture.Store.Balance.PhysicalQuantity);
        Assert.Equal(reservedBefore, fixture.Store.Balance.ReservedQuantity);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
