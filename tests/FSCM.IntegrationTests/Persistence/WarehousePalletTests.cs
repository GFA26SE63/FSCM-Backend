using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Application.Features.InventoryLocks;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.InventoryLocks;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using FSCM.Persistence.Migrations;

namespace FSCM.IntegrationTests.Persistence;

public sealed class PalletPostgresFactAttribute : FactAttribute
{
    public PalletPostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("FSCM_PALLET_TEST_POSTGRES")))
            Skip = "Set FSCM_PALLET_TEST_POSTGRES to an isolated local PostgreSQL cluster.";
    }
}

public sealed class WarehousePalletTests
{
    [PalletPostgresFact]
    public async Task Factory_carton_scans_cannot_receive_another_lot_and_store_only_scanned_cartons()
    {
        await using var f = await Fixture.Create();
        await using var db = f.Open();
        var product = await db.ProductRecords.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var today = FactoryTraceabilityService.VietnamDate(now);
        var batch = new FactoryProductionBatch
        {
            Id = Guid.NewGuid(), Code = "BID-SCAN", FactoryCode = "F1", ProductionLine = "A", DailySequence = 1,
            ProductId = product.Id, Sku = product.Sku, ProductName = product.Name, UnitsPerCarton = 1,
            ProductionDate = today.AddDays(-1), ExpirationDate = today.AddDays(30),
            OperationKey = "factory-scan-lot", CreatedAt = now, CreatedByUserId = f.Actor
        };
        var line = new FactoryPallet
        {
            Id = Guid.NewGuid(), Code = "CDL-TEST", ProductionBatchId = batch.Id,
            Status = "Dispatched", DestinationWarehouseId = f.Warehouse
        };
        var manifest = new PalletManifest(line, batch, product.Sku, product.Name,
            new[] { "CID-LOT-001", "CID-LOT-002", "CID-LOT-003" }.Select((code, index) => new FactoryCarton
                { Id = Guid.NewGuid(), Code = code, PalletId = line.Id, Sequence = index + 1 }).ToArray());
        var receipt = Guid.NewGuid();
        var dispatch = Guid.NewGuid();
        db.Add(new WarehouseDocument
        {
            Id = receipt, WarehouseId = f.Warehouse, Code = "PNK-SCAN", Kind = "Receipt", Reason = "Factory",
            Status = "Open", Version = 1, OperationKey = $"factory-dispatch:{dispatch:N}", CreatedAt = now, CreatedByUserId = f.Actor
        });
        db.Add(new AuditLog
        {
            Id = Guid.NewGuid(), UserAccountId = f.Actor, EntityName = nameof(WarehouseDocument), EntityId = receipt,
            Action = "FactoryReceiptExpectedPallets", CreatedAt = now,
            NewValues = JsonSerializer.Serialize(new FactoryReceiptExpectation(dispatch, "PXN-SCAN", null, null,
                [new(line.Id, line.Code, batch.Code, product.Sku, product.Name, 3, batch.ExpirationDate)]))
        });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        using var http = new HttpClient(new ManifestResponse(manifest)) { BaseAddress = new Uri("http://factory.test/") };
        var service = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(http)));
        var codes = await service.FactoryReceiptCartonCodesAsync(receipt, line.Code, null, f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(["CID-LOT-001", "CID-LOT-002", "CID-LOT-003"], codes);
        var invalid = new FactoryCartonCountRequest(1, Guid.NewGuid(),
            new(line.Id, 1, Reason: "Thiếu một thùng", ReceivedCodes: ["CID-OTHER-LOT"]));
        await Assert.ThrowsAsync<PickingOperationException>(() =>
            service.ReceiveFactoryCartonCountAsync(receipt, invalid, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Empty(await db.WarehouseDocumentCartons.Where(c => c.DocumentId == receipt).ToArrayAsync());

        var valid = new FactoryCartonCountRequest(1, Guid.NewGuid(),
            new(line.Id, 2, Reason: "Thiếu một thùng", ReceivedCodes: [codes[0], codes[1]],
                DamagedCartons: [new(codes[1], "Damaged", "Vỡ thùng", "Q01")]));
        await service.ReceiveFactoryCartonCountAsync(receipt, valid, f.Actor, SystemRoles.WarehouseKeeper, default);
        var label = await db.BatchQrLabelRecords.SingleAsync(row => row.QrCode == codes[0]);
        Assert.Null(label.CurrentPalletId);
        Assert.False(await db.BatchQrLabelRecords.AnyAsync(row => row.QrCode == codes[1]));
        Assert.Equal(codes[0], (await db.WarehouseDocumentCartons.SingleAsync(row => row.DocumentId == receipt)).CartonId);
        var held = Assert.Single(await service.ListDocumentQuarantineAsync(receipt, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(codes[1], held.CartonCode);
        Assert.Equal("Q01", held.Location);
        Assert.Equal(1, await db.InventoryBalanceRecords.Where(row => row.BatchId == label.BatchId).Select(row => row.PhysicalQuantity).SingleAsync());

        var otherBatchId = Guid.NewGuid();
        var otherPallet = new FactoryPallet { Id = Guid.NewGuid(), Code = "PID-OTHER",
            ProductionBatchId = otherBatchId, Status = "Dispatched", DestinationWarehouseId = f.Warehouse };
        var unlinked = new PalletManifest(otherPallet, new FactoryProductionBatch
            { Id = otherBatchId, ProductId = product.Id, UnitsPerCarton = batch.UnitsPerCarton,
                ProductionDate = today, ExpirationDate = today.AddDays(30) },
            product.Sku, product.Name, [new() { Id = Guid.NewGuid(), PalletId = otherPallet.Id, Code = "CID-UNLINKED", Sequence = 1 }]);
        using var otherHttp = new HttpClient(new ManifestResponse(unlinked)) { BaseAddress = http.BaseAddress };
        var otherService = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(otherHttp)));
        await Assert.ThrowsAsync<PickingOperationException>(() => otherService.FactoryReceiptCartonCodesAsync(
            receipt, otherPallet.Code, line.Code, f.Actor, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => otherService.ReceiveFactorySupplementAsync(receipt,
            new(otherPallet.Code, 2, [], Supplement: new(Guid.NewGuid(), line.Code, ["CID-UNLINKED"], "Nhận bù")),
            f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.False(await db.BatchQrLabelRecords.AnyAsync(row => row.QrCode == "CID-UNLINKED"));

        var original = await db.WarehouseDocuments.SingleAsync(row => row.Id == receipt);
        original.Status = "Posted";
        original.PostedAt = now;
        await db.SaveChangesAsync();
        var replacementPallet = new FactoryPallet { Id = Guid.NewGuid(), Code = "CDL-REPLACEMENT",
            ProductionBatchId = batch.Id, Status = "Dispatched", DestinationWarehouseId = f.Warehouse };
        var replacement = new PalletManifest(replacementPallet, batch, product.Sku, product.Name,
            [new() { Id = Guid.NewGuid(), PalletId = replacementPallet.Id, Code = "CID-REPLACEMENT", Sequence = 1 }],
            new FactoryReplacementSource(dispatch, line.Id, receipt, "PXN-REPLACEMENT"));
        using var supplementHttp = new HttpClient(new ManifestResponse(replacement)) { BaseAddress = http.BaseAddress };
        var supplementService = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(supplementHttp)));
        var supplementId = await supplementService.ReceiveFactorySupplementAsync(receipt,
            new(replacementPallet.Code, original.Version, [], Supplement: new(Guid.NewGuid(), line.Code,
                ["CID-REPLACEMENT"], "Nhận bù", ReceivedCount: 1,
                DamagedCartons: [new("CID-REPLACEMENT", "Damaged", "Vỡ thùng", "Q02")])),
            f.Actor, SystemRoles.WarehouseKeeper, default);
        var supplementHeld = Assert.Single(await supplementService.ListDocumentQuarantineAsync(supplementId,
            f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("CID-REPLACEMENT", supplementHeld.CartonCode);
        Assert.Equal("Q02", supplementHeld.Location);
        Assert.False(await db.BatchQrLabelRecords.AnyAsync(row => row.QrCode == "CID-REPLACEMENT"));
        Assert.Equal(1, await db.InventoryBalanceRecords.Where(row => row.BatchId == label.BatchId).Select(row => row.PhysicalQuantity).SingleAsync());
        var row = Assert.Single(await supplementService.ReceiptReportsAsync(receipt, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Contains(codes[2], row.OutstandingReplacementCartonCodes!);
    }

    private sealed class ManifestResponse(PalletManifest manifest) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(manifest) });
    }

    [PalletPostgresFact]
    public async Task Failed_transfer_can_be_reassigned_and_retains_the_previous_attempt()
    {
        await using var f = await Fixture.Create();
        var transfer = new WarehouseTransfer
        {
            Id = Guid.NewGuid(), SourceIssueDocumentId = f.Document, TransferCode = "DPL-TEST",
            SourceWarehouseId = f.Warehouse, DestinationWarehouseId = f.OtherWarehouse,
            CreatedByUserId = f.Actor, Status = "Approved", Version = 1
        };
        var first = new Driver { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, Code = "D1", FullName = "First driver",
            LicenseNumber = "L1", IsActive = true };
        var second = new Driver { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, Code = "D2", FullName = "Second driver",
            LicenseNumber = "L2", IsActive = true };
        var firstVehicle = new Vehicle { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, PlateNumber = "TEST-01",
            VehicleType = "Truck", Capacity = 10, IsActive = true };
        var secondVehicle = new Vehicle { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, PlateNumber = "TEST-02",
            VehicleType = "Truck", Capacity = 10, IsActive = true };
        await using (var setup = f.Open())
        {
            (await setup.WarehouseDocuments.SingleAsync()).Status = "Posted";
            setup.AddRange(transfer, first, second, firstVehicle, secondVehicle);
            await setup.SaveChangesAsync();
        }

        await f.Call(service => service.AssignTransferTransportAsync(transfer.Id, first.Id, firstVehicle.Id, 1, f.Actor, SystemRoles.Admin, default));
        await f.Call(service => service.FailTransferTransportAsync(transfer.Id, 2, "Xe hỏng", f.Actor, SystemRoles.Admin, default));
        await using (var failed = f.Open())
            Assert.Equal("DeliveryFailed", (await failed.WarehouseTransferRecords.SingleAsync()).Status);
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(service =>
            service.AssignTransferTransportAsync(transfer.Id, second.Id, secondVehicle.Id, 2, f.Actor, SystemRoles.Admin, default)));
        await f.Call(service => service.AssignTransferTransportAsync(transfer.Id, second.Id, secondVehicle.Id, 3, f.Actor, SystemRoles.Admin, default));

        await using var verify = f.Open();
        var restarted = await verify.WarehouseTransferRecords.SingleAsync();
        Assert.Equal("InTransit", restarted.Status);
        Assert.Equal(second.Id, restarted.DriverId);
        Assert.Equal(secondVehicle.Id, restarted.VehicleId);
        Assert.Equal(4, restarted.Version);
        var events = await verify.WarehouseTransferEventRecords.OrderBy(e => e.OccurredAt).ToArrayAsync();
        Assert.Equal(["Assigned", "DeliveryFailed", "Reassigned"], events.Select(e => e.Action));
        Assert.Contains("First driver", events[1].Note);
        Assert.Contains("TEST-01", events[1].Note);
        Assert.Contains("Xe hỏng", events[1].Note);
        Assert.Equal(5, (await verify.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
        Assert.Equal("Posted", (await verify.WarehouseDocuments.SingleAsync()).Status);
    }

    [PalletPostgresFact]
    public async Task Carton_hold_allows_picking_the_unlocked_remainder_then_releases_only_the_held_carton()
    {
        await using var f = await Fixture.Create();
        InventoryLockResult hold;
        await using (var db = f.Open())
        {
            var batch = await db.BatchRecords.SingleAsync();
            var locks = new InventoryLockService(new InventoryLockStore(db), TimeProvider.System);
            hold = await locks.CreateAsync(f.Actor, SystemRoles.WarehouseKeeper,
                new(batch.Id, 0, InventoryLockReasons.Damaged, null, CartonCode: "C1"), default);
            Assert.Equal(1, hold.LockedQuantity);
            Assert.False(hold.RequiresResolution);
        }

        var pallet = await f.Detail("P1");
        Assert.Equal("Quarantined", Assert.Single(pallet.Cartons, carton => carton.Code == "C1").Status);
        await f.Call(service => service.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), pallet.Code, pallet.ContentToken, "Negative", 4, ["C1"], 1),
            f.Actor, SystemRoles.WarehouseKeeper, default));

        await using var verify = f.Open();
        var inventoryLocks = new InventoryLockService(new InventoryLockStore(verify), TimeProvider.System);
        await inventoryLocks.ReleaseAsync(hold.Id, f.Actor, SystemRoles.WarehouseKeeper, new(hold.Version, null), default);
        var remaining = Assert.Single((await f.Detail("P1")).Cartons);
        Assert.Equal("C1", remaining.Code);
        Assert.Equal("Available", remaining.Status);
        Assert.Equal(5, (await verify.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
        Assert.Equal(4, await verify.WarehouseDocumentCartons.CountAsync());
    }

    [PalletPostgresFact]
    public async Task Pallet_hold_locks_and_releases_all_its_batches_together()
    {
        await using var f = await Fixture.Create();
        await using var db = f.Open();
        var batch = await db.BatchRecords.SingleAsync();
        var other = new Batch { Id = Guid.NewGuid(), WarehouseId = batch.WarehouseId, ProductId = batch.ProductId,
            BatchCode = "B2", Quantity = 1, ProductionDate = batch.ProductionDate.AddDays(-1), ExpirationDate = batch.ExpirationDate,
            ExpiryStatus = batch.ExpiryStatus, StockStatus = batch.StockStatus, Version = 1 };
        var onHand = await db.InventoryBalanceRecords.SingleAsync();
        batch.Quantity--; onHand.PhysicalQuantity--; onHand.AvailableQuantity--;
        (await db.BatchQrLabelRecords.SingleAsync(label => label.QrCode == "C5")).BatchId = other.Id;
        db.AddRange(other, new InventoryBalance { Id = Guid.NewGuid(), BatchId = other.Id, PhysicalQuantity = 1,
            AvailableQuantity = 1, Version = 1 });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var locks = new InventoryLockService(new InventoryLockStore(db), TimeProvider.System);
        var hold = await locks.CreateAsync(f.Actor, SystemRoles.WarehouseKeeper,
            new(batch.Id, 0, InventoryLockReasons.Damaged, null, PalletCode: "P1"), default);
        Assert.Equal(2, await db.InventoryLockRecords.CountAsync());
        Assert.All((await f.Detail("P1")).Cartons, carton => Assert.Equal("Quarantined", carton.Status));
        await locks.ReleaseAsync(hold.Id, f.Actor, SystemRoles.WarehouseKeeper, new(hold.Version, null), default);
        Assert.All((await f.Detail("P1")).Cartons, carton => Assert.Equal("Available", carton.Status));
        Assert.Equal(0, await db.InventoryLockRecords.CountAsync(item => item.Status == InventoryLockStatuses.Active));
    }

    [PalletPostgresFact]
    public async Task Fifty_carton_pallet_negative_pick_selects_exact_forty_and_retains_scanned_ten()
    {
        await using var f = await Fixture.Create(50, 40);
        var pallet = await f.Detail("P1");
        var retained = Enumerable.Range(1, 10).Select(i => $"C{i}").ToArray();
        var expected = Enumerable.Range(11, 40).Select(i => $"C{i}").Order(StringComparer.Ordinal).ToArray();
        await f.Call(s => s.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), pallet.Code, pallet.ContentToken, "Negative", 40, retained, 1), f.Actor, SystemRoles.WarehouseKeeper, default));
        await using var db = f.Open();
        Assert.Equal(expected, (await db.WarehouseDocumentCartons.Select(c => c.CartonId).ToArrayAsync()).Order(StringComparer.Ordinal));
        Assert.Equal(retained.Order(StringComparer.Ordinal), (await f.Detail("P1")).Cartons.Select(c => c.Code).Order(StringComparer.Ordinal));
        var balance = await db.InventoryBalanceRecords.SingleAsync();
        Assert.Equal(50, balance.PhysicalQuantity);
        Assert.Equal(40, balance.ReservedQuantity);
    }

    [PalletPostgresFact]
    public async Task Negative_transfer_picking_preserves_retained_ids_and_retries_without_changing_stock()
    {
        await using var f = await Fixture.Create();
        var pallet = await f.Detail("P1");
        var pick = new PickWarehousePalletRequest(Guid.NewGuid(), "P1", pallet.ContentToken, "Negative", 4, ["C1"], 1);
        await f.Call(s => s.PickWarehousePalletAsync(f.Document, pick, f.Actor, SystemRoles.WarehouseKeeper, default));
        await f.Call(s => s.PickWarehousePalletAsync(f.Document, pick, f.Actor, SystemRoles.WarehouseKeeper, default));
        await using var db = f.Open();
        Assert.Equal(new[] { "C2", "C3", "C4", "C5" }, await db.WarehouseDocumentCartons.OrderBy(c => c.CartonId).Select(c => c.CartonId).ToArrayAsync());
        Assert.Equal("Available", (await db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C1")).Status);
        Assert.All(await db.BatchQrLabelRecords.Where(l => l.QrCode != "C1").ToArrayAsync(), l => {
            Assert.Equal("Picked", l.Status); Assert.Null(l.CurrentPalletId);
        });
        Assert.Equal(5, (await db.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
        Assert.Single((await f.Detail("P1")).Cartons);
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(s => s.PickWarehousePalletAsync(f.Document,
            pick with { Quantity = 3 }, f.Actor, SystemRoles.WarehouseKeeper, default)));
        await f.Call(s => s.RemoveCartonAsync(f.Document, "C2", null, "Đếm lại", 5, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(2, (await f.Detail("P1")).Cartons.Length);
    }

    [PalletPostgresFact]
    public async Task Move_updates_current_membership_and_invalidates_prior_pick_snapshot()
    {
        await using var f = await Fixture.Create();
        var source = await f.Detail("P1");
        var target = await f.Call(s => s.CreateWarehousePalletAsync(new(Guid.NewGuid(), f.Warehouse), f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Matches(@"^WPL-\d{8}-\d{4,}$", target.Code);
        var move = new MoveWarehousePalletRequest(Guid.NewGuid(), f.Warehouse, "P1", target.Code,
            source.ContentToken, target.ContentToken, ["C1"], false);
        var moved = await f.Call(s => s.MoveWarehousePalletAsync(move, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal("C1", Assert.Single(moved.Cartons).Code);
        await f.Call(s => s.MoveWarehousePalletAsync(move, f.Actor, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(s => s.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), "P1", source.ContentToken, "Negative", 4, ["C1"], 1), f.Actor, SystemRoles.WarehouseKeeper, default)));
        var refreshed = await f.Detail("P1");
        await f.Call(s => s.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), "P1", refreshed.ContentToken, "Full", 4, [], 1), f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Empty((await f.Detail("P1")).Cartons);
        Assert.Single((await f.Detail(target.Code)).Cartons);
    }

    [PalletPostgresFact]
    public async Task Wrong_scope_or_excess_demand_rejects_entire_pallet_without_partial_picks()
    {
        await using var f = await Fixture.Create();
        var pallet = await f.Detail("P1");
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(s => s.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), "P1", pallet.ContentToken, "Full", 5, [], 1), f.Actor, SystemRoles.WarehouseKeeper, default)));
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(s => s.WarehousePalletDetailAsync(f.OtherWarehouse, "P1", f.Actor, SystemRoles.WarehouseKeeper, default)));
        await using var db = f.Open();
        Assert.Empty(await db.WarehouseDocumentCartons.ToArrayAsync());
        Assert.All(await db.BatchQrLabelRecords.ToArrayAsync(), l => Assert.Equal("Available", l.Status));
    }

    [PalletPostgresFact]
    public async Task Move_all_empties_source_and_unassigned_cartons_can_be_scanned_onto_pallet()
    {
        await using var f = await Fixture.Create();
        var source = await f.Detail("P1");
        var target = await f.Call(s => s.CreateWarehousePalletAsync(new(Guid.NewGuid(), f.Warehouse), f.Actor, SystemRoles.WarehouseKeeper, default));
        var request = new MoveWarehousePalletRequest(Guid.NewGuid(), f.Warehouse, source.Code, target.Code,
            source.ContentToken, target.ContentToken, [], true);
        var moved = await f.Call(s => s.MoveWarehousePalletAsync(request, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(5, moved.Cartons.Length);
        Assert.Empty((await f.Detail(source.Code)).Cartons);
        await using (var db = f.Open())
        {
            var loose = await db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C1");
            loose.CurrentPalletId = null; loose.Version++;
            await db.SaveChangesAsync();
        }
        var before = await f.Detail(target.Code);
        var grouped = await f.Call(s => s.MoveWarehousePalletAsync(new(Guid.NewGuid(), f.Warehouse, null, target.Code,
            null, before.ContentToken, ["C1"], false), f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Equal(5, grouped.Cartons.Length);
    }

    [PalletPostgresFact]
    public async Task Failure_on_later_carton_rolls_back_earlier_scans_and_membership_changes()
    {
        await using var f = await Fixture.Create();
        await using (var db = f.Open())
        {
            var original = await db.BatchRecords.SingleAsync();
            var expired = new Batch { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, ProductId = original.ProductId, BatchCode = "EXPIRED",
                ProductionDate = original.ProductionDate.AddDays(-90), ExpirationDate = original.ProductionDate.AddDays(-1), ExpiryStatus = "Expired", StockStatus = "InStock", Quantity = 1, Version = 1 };
            db.Add(expired);
            (await db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C5")).BatchId = expired.Id;
            db.Add(new WarehouseDocumentLine { Id = Guid.NewGuid(), DocumentId = f.Document, BatchId = expired.Id, BatchCode = expired.BatchCode,
                ProductId = expired.ProductId, Sku = "SKU1", Quantity = 1 });
            await db.SaveChangesAsync();
        }
        var pallet = await f.Detail("P1");
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(s => s.PickWarehousePalletAsync(f.Document,
            new(Guid.NewGuid(), "P1", pallet.ContentToken, "Full", 5, [], 1), f.Actor, SystemRoles.WarehouseKeeper, default)));
        await using var check = f.Open();
        Assert.Empty(await check.WarehouseDocumentCartons.ToArrayAsync());
        Assert.All(await check.BatchQrLabelRecords.ToArrayAsync(), l => { Assert.Equal("Available", l.Status); Assert.NotNull(l.CurrentPalletId); });
        Assert.Equal(1, (await check.WarehouseDocuments.SingleAsync()).Version);
    }

    [PalletPostgresFact]
    public async Task Concurrent_negative_picks_commit_only_one_complete_selection()
    {
        await using var f = await Fixture.Create();
        var pallet = await f.Detail("P1");
        async Task<bool> Pick(string retained)
        {
            try { await f.Call(s => s.PickWarehousePalletAsync(f.Document, new(Guid.NewGuid(), "P1", pallet.ContentToken,
                "Negative", 4, [retained], 1), f.Actor, SystemRoles.WarehouseKeeper, default)); return true; }
            catch (PickingOperationException) { return false; }
        }
        var outcomes = await Task.WhenAll(Pick("C1"), Pick("C2"));
        Assert.Single(outcomes, success => success);
        await using var db = f.Open();
        Assert.Equal(4, await db.WarehouseDocumentCartons.CountAsync());
        Assert.Single((await f.Detail("P1")).Cartons);
    }

    [PalletPostgresFact]
    public async Task Upgrade_backfills_available_factory_cartons_and_grants_existing_warehouse_roles()
    {
        await using var f = await Fixture.Create();
        await using var db = f.Open();
        var stock = await db.BatchRecords.SingleAsync();
        var factoryBatch = new FactoryProductionBatch { Id = Guid.NewGuid(), Code = "BID-1", FactoryCode = "F01", ProductionLine = "A",
            DailySequence = 1, ProductId = stock.ProductId, Sku = "SKU1", ProductName = "Milk", ProductionDate = stock.ProductionDate,
            ExpirationDate = stock.ExpirationDate, UnitsPerCarton = 12, OperationKey = "factory", CreatedByUserId = f.Actor };
        var factoryPallet = new FactoryPallet { Id = Guid.NewGuid(), ProductionBatchId = factoryBatch.Id, Code = "PID-1", Status = "Received" };
        db.AddRange(factoryBatch, factoryPallet);
        for (var i = 1; i <= 5; i++) db.Add(new FactoryCarton { Id = Guid.NewGuid(), PalletId = factoryPallet.Id, Code = $"C{i}", Sequence = i });
        var role = await db.RoleDefinitionRecords.SingleAsync();
        db.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = role.Id, PermissionKey = "warehouse-trace" });
        db.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = role.Id, PermissionKey = "warehouse-outbound" });
        var delegated = new RoleDefinition { Id = Guid.NewGuid(), Code = "CUSTOM_OPERATOR", BaseRole = "Operator", Name = "Delegated warehouse operator" };
        var ordinary = new RoleDefinition { Id = Guid.NewGuid(), Code = "Operator", BaseRole = "Operator", Name = "Operator" };
        db.AddRange(delegated, ordinary);
        db.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = delegated.Id, PermissionKey = "warehouse-trace" });
        db.Add(new RolePermission { Id = Guid.NewGuid(), RoleId = delegated.Id, PermissionKey = "warehouse-outbound" });
        (await db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C5")).Status = "Picked";
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        await db.Database.ExecuteSqlRawAsync("""
            DROP TABLE "WAREHOUSE_PALLET" CASCADE;
            ALTER TABLE "BATCH_QR_LABEL" DROP COLUMN "CurrentPalletId";
            ALTER TABLE "WAREHOUSE_DOCUMENT_CARTON" DROP COLUMN "SourcePalletId", DROP COLUMN "ScanMethod";
            """);
        var migration = new AddWarehousePalletPicking { ActiveProvider = db.Database.ProviderName! };
        var commands = db.GetService<IMigrationsSqlGenerator>().Generate(migration.UpOperations);
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            foreach (var command in commands) await db.Database.ExecuteSqlRawAsync(command.CommandText);
            await transaction.CommitAsync();
        }
        var pallet = await f.Detail("PID-1");
        Assert.Equal(4, pallet.Cartons.Length);
        Assert.DoesNotContain(pallet.Cartons, c => c.Code == "C5");
        Assert.All(await db.Set<FactoryCarton>().ToArrayAsync(), c => Assert.Equal(factoryPallet.Id, c.PalletId));
        Assert.Equal(5, (await db.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
        var grants = await db.RolePermissionRecords.Where(p => p.RoleId == role.Id).Select(p => p.PermissionKey).ToArrayAsync();
        Assert.Contains("api:WarehousePallets.Move", grants);
        Assert.Contains("api:WarehouseDocuments.PickPallet", grants);
        var delegatedGrants = await db.RolePermissionRecords.Where(p => p.RoleId == delegated.Id).Select(p => p.PermissionKey).ToArrayAsync();
        Assert.Contains("api:WarehousePallets.Move", delegatedGrants);
        Assert.Contains("api:WarehouseDocuments.PickPallet", delegatedGrants);
        Assert.Empty(await db.RolePermissionRecords.Where(p => p.RoleId == ordinary.Id && p.PermissionKey.StartsWith("api:WarehousePallets.")).ToArrayAsync());
    }

    [PalletPostgresFact]
    public async Task Factory_replacement_counts_missing_and_disposed_cartons_but_never_released_or_pending_damage()
    {
        await using var f = await Fixture.Create();
        var receipt = Guid.NewGuid();
        var productionId = Guid.NewGuid();
        var palletId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var date = DateOnly.FromDateTime(now.AddHours(7).DateTime);
        var codes = new[] { "CID-MISSING", "CID-DISPOSED", "CID-RELEASED", "CID-PENDING" };
        var cartons = codes.Select((code, index) => new FactoryCarton
            { Id = Guid.NewGuid(), PalletId = palletId, Code = code, Sequence = index + 1 }).ToArray();
        await using (var db = f.Open())
        {
            var batch = await db.BatchRecords.SingleAsync();
            batch.FactoryProductionBatchId = productionId;
            batch.WarehouseReceiptDate = date;
            db.AddRange(
                new WarehouseDocument { Id = receipt, WarehouseId = f.Warehouse, Code = "PNK-FACTORY", Kind = "Receipt",
                    Reason = "Factory", CreatedByUserId = f.Actor, OperationKey = "factory-test", Status = "Posted", CreatedAt = now, PostedAt = now },
                new FactoryProductionBatch { Id = productionId, Code = "BID-FACTORY", FactoryCode = "F1", ProductionLine = "A",
                    DailySequence = 1, ProductId = batch.ProductId, Sku = "SKU1", ProductName = "Milk", UnitsPerCarton = 2,
                    ProductionDate = date.AddDays(-1), ExpirationDate = date.AddDays(30), OperationKey = "bid-test", CreatedByUserId = f.Actor, CreatedAt = now },
                new WarehouseDocumentLine { Id = Guid.NewGuid(), DocumentId = receipt, BatchId = batch.Id, BatchCode = batch.BatchCode,
                    ProductId = batch.ProductId, Sku = "SKU1" },
                new FactoryPallet { Id = palletId, ProductionBatchId = productionId, Code = "PID-FACTORY", Status = "Received",
                    DestinationWarehouseId = f.Warehouse, ReceiptDocumentId = receipt, ReceivedAt = now,
                    ReceiptInspectionJson = System.Text.Json.JsonSerializer.Serialize(codes.Select((code, index) =>
                        new ReceiptCartonInspection(code, index == 0 ? "Missing" : "Damaged", "Kiểm đếm", index == 0 ? null : "Q01"))) });
            db.AddRange(cartons);
            await db.SaveChangesAsync();
        }

        Task<PalletReceiptReport[]> Report() => f.Call(s => s.ReceiptReportsAsync(receipt, f.Actor, SystemRoles.Admin, default));
        Assert.Equal(new[] { codes[0] }, Assert.Single(await Report()).OutstandingReplacementCartonCodes);
        await f.Call(s => s.ResolveDocumentQuarantineAsync(receipt, new(1, cartons[1].Id, false, "Tiêu hủy"), f.Actor, SystemRoles.Admin, default));
        await f.Call(s => s.ResolveDocumentQuarantineAsync(receipt, new(2, cartons[2].Id, true, "Đạt kiểm định"), f.Actor, SystemRoles.Admin, default));

        var report = Assert.Single(await Report());
        Assert.Equal("BID-FACTORY", report.BatchCode);
        Assert.Equal(new[] { codes[0] }, report.MissingCartonCodes);
        Assert.Equal(codes[..2], report.ReplacementCartonCodes);
        Assert.Equal(codes[..2], report.OutstandingReplacementCartonCodes);
    }

    private sealed class Fixture : IAsyncDisposable
    {
        public Guid Actor = Guid.NewGuid(), Warehouse = Guid.NewGuid(), OtherWarehouse = Guid.NewGuid(), Document = Guid.NewGuid();
        private DbContextOptions<AppDbContext> options = null!;
        public AppDbContext Open() => new(options);
        public async Task<T> Call<T>(Func<WarehouseWorkService, Task<T>> action)
        {
            await using var db = Open();
            return await action(new(db, null!, null!, null!, null!, TimeProvider.System, null!));
        }
        public Task<WarehousePalletDetail> Detail(string code) => Call(s => s.WarehousePalletDetailAsync(Warehouse, code, Actor, SystemRoles.WarehouseKeeper, default));
        public static async Task<Fixture> Create(int quantity = 5, int requested = 4)
        {
            var f = new Fixture();
            var cs = new Npgsql.NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("FSCM_PALLET_TEST_POSTGRES"));
            Assert.True(cs.Host is "127.0.0.1" or "localhost");
            cs.Database = $"fscm_pallet_test_{Guid.NewGuid():N}";
            f.options = new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(cs.ConnectionString).Options;
            await using var db = f.Open();
            await db.Database.EnsureCreatedAsync();
            var region = new Region { Id = Guid.NewGuid(), Code = "R", Name = "R", IsActive = true };
            var category = new ProductCategory { Id = Guid.NewGuid(), Code = "CAT", Name = "CAT", IsActive = true };
            var role = new RoleDefinition { Id = Guid.NewGuid(), Code = "WarehouseKeeper", BaseRole = "WarehouseKeeper", Name = "Keeper", IsSystem = true };
            var product = new Product { Id = Guid.NewGuid(), ProductCategoryId = category.Id, Sku = "SKU1", Name = "Milk", Unit = "Carton", Status = "Published",
                ShelfLifeHours = 1000, NearDateThresholdHours = 24 };
            var batch = new Batch { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, ProductId = product.Id, BatchCode = "B1", Quantity = quantity,
                ProductionDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1), ExpirationDate = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(30), ExpiryStatus = "Valid", StockStatus = "InStock", Version = 1 };
            var pallet = new WarehousePallet { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, Code = "P1", Version = 1, CreatedAt = DateTimeOffset.UtcNow };
            db.AddRange(region, category, role, product, batch, pallet,
                new UserAccount { Id = f.Actor, FullName = "Keeper", Email = "keeper@test", Role = "WarehouseKeeper", RoleDefinition = role, IdentityProvider = "Local", IsActive = true },
                new Warehouse { Id = f.Warehouse, Code = "W1", Name = "W1", RegionId = region.Id, IsActive = true },
                new Warehouse { Id = f.OtherWarehouse, Code = "W2", Name = "W2", RegionId = region.Id, IsActive = true },
                new UserWarehouseAssignment { Id = Guid.NewGuid(), UserAccountId = f.Actor, WarehouseId = f.Warehouse, IsActive = true },
                new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = quantity, AvailableQuantity = quantity - requested, ReservedQuantity = requested, Version = 1 },
                new WarehouseDocument { Id = f.Document, WarehouseId = f.Warehouse, DestinationWarehouseId = f.OtherWarehouse, Code = "PXK1", Kind = "Issue", Reason = "Transfer", CreatedByUserId = f.Actor, OperationKey = "doc", Status = "Open", Version = 1 },
                new WarehouseDocumentLine { Id = Guid.NewGuid(), DocumentId = f.Document, BatchId = batch.Id, BatchCode = batch.BatchCode, ProductId = product.Id, Sku = product.Sku, Quantity = requested });
            for (var i = 1; i <= quantity; i++) db.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = f.Warehouse,
                CurrentPalletId = pallet.Id, QrCode = $"C{i}", Quantity = 1, Status = "Available", Version = 1 });
            await db.SaveChangesAsync();
            return f;
        }
        public async ValueTask DisposeAsync() { await using var db = Open(); await db.Database.EnsureDeletedAsync(); }
    }
}
