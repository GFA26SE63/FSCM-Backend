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
        var supplementWork = await supplementService.GetAsync(supplementId, f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(receipt, supplementWork.OriginalFactoryReceiptId);
        Assert.Equal("Q02", supplementHeld.Location);
        Assert.False(await db.BatchQrLabelRecords.AnyAsync(row => row.QrCode == "CID-REPLACEMENT"));
        Assert.Equal(1, await db.InventoryBalanceRecords.Where(row => row.BatchId == label.BatchId).Select(row => row.PhysicalQuantity).SingleAsync());
        var row = Assert.Single(await supplementService.ReceiptReportsAsync(receipt, f.Actor, SystemRoles.WarehouseKeeper, default));
        Assert.Contains(codes[2], row.OutstandingReplacementCartonCodes!);
    }

    [PalletPostgresFact]
    public Task Legacy_open_factory_receipt_can_resume_by_scanning_cartons_without_a_pallet_action() => LegacyReceiptByCartonCount(1);

    [PalletPostgresFact]
    public Task Legacy_factory_receipt_with_all_cartons_missing_closes_without_creating_empty_stock() => LegacyReceiptByCartonCount(0);

    private static async Task LegacyReceiptByCartonCount(int acceptedCount)
    {
        await using var f = await Fixture.Create();
        await using var db = f.Open();
        var product = await db.ProductRecords.SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var today = FactoryTraceabilityService.VietnamDate(now);
        var source = new FactoryProductionBatch { Id = Guid.NewGuid(), Code = "BID-LEGACY", FactoryCode = "F1",
            ProductionLine = "A", DailySequence = 1, ProductId = product.Id, Sku = product.Sku,
            ProductName = product.Name, UnitsPerCarton = 1, ProductionDate = today,
            ExpirationDate = today.AddDays(30), OperationKey = "legacy-source", CreatedAt = now, CreatedByUserId = f.Actor };
        var line = new FactoryPallet { Id = Guid.NewGuid(), Code = "PID-LEGACY", ProductionBatchId = source.Id,
            Status = "Dispatched", DestinationWarehouseId = f.Warehouse };
        var manifest = new PalletManifest(line, source, product.Sku, product.Name,
            new[] { "CID-LEGACY-1", "CID-LEGACY-2" }.Select((code, index) => new FactoryCarton {
                Id = Guid.NewGuid(), PalletId = line.Id, Code = code, Sequence = index + 1 }).ToArray());
        var id = Guid.NewGuid();
        db.Add(new WarehouseDocument { Id = id, WarehouseId = f.Warehouse, Code = "PNK-LEGACY", Kind = "Receipt",
            Reason = "Factory", Status = "Open", Version = 1, OperationKey = $"factory-pallet:{line.Id:N}",
            CreatedAt = now, CreatedByUserId = f.Actor });
        await db.SaveChangesAsync();
        using var http = new HttpClient(new ManifestResponse(manifest)) { BaseAddress = new Uri("https://factory.invalid/") };
        var service = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(http)));
        var dispatch = new FactoryInboundPallet(line.Id, line.Code, f.Warehouse, null, source.Code,
            product.Sku, product.Name, 2, source.ExpirationDate);
        using var wrongWarehouseHttp = new HttpClient(new ManifestResponse(manifest, dispatch with { DestinationWarehouseId = f.OtherWarehouse }))
            { BaseAddress = new Uri("https://factory.invalid/") };
        var wrongWarehouseService = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(wrongWarehouseHttp)));
        Assert.Equal("conflict", (await Assert.ThrowsAsync<PickingOperationException>(() =>
            wrongWarehouseService.FactoryExpectationAsync(id, f.Actor, SystemRoles.WarehouseKeeper, default))).Code);
        using var changedCountHttp = new HttpClient(new ManifestResponse(manifest, dispatch with { CartonCount = 3 }))
            { BaseAddress = new Uri("https://factory.invalid/") };
        var changedCountService = new WarehouseWorkService(db, null!, null!, null!, null!, TimeProvider.System,
            new FactoryTraceabilityService(db, new FactoryHttpGateway(changedCountHttp)));
        Assert.Equal("conflict", (await Assert.ThrowsAsync<PickingOperationException>(() =>
            changedCountService.ReceiveFactoryCartonCountAsync(id, new(1, Guid.NewGuid(), new(line.Id, 2)),
                f.Actor, SystemRoles.WarehouseKeeper, default))).Code);
        Assert.False(await db.WarehouseDocumentCartons.AnyAsync(row => row.DocumentId == id));
        var expected = await service.FactoryExpectationAsync(id, f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.NotNull(expected);
        Assert.Equal(line.Id, Assert.Single(expected.Pallets).PalletId);
        Assert.Equal(2, expected.Pallets[0].CartonCount);
        await service.ReceiveFactoryCartonCountAsync(id, new(1, Guid.NewGuid(),
            new(line.Id, acceptedCount, Reason: "Missing cartons", ReceivedCodes: acceptedCount == 0 ? [] : ["CID-LEGACY-1"])),
            f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal(acceptedCount, await db.WarehouseDocumentCartons.CountAsync(x => x.DocumentId == id));
        if (acceptedCount == 1)
            Assert.Equal("CID-LEGACY-1", (await db.WarehouseDocumentCartons.SingleAsync(x => x.DocumentId == id)).CartonId);
        else
        {
            Assert.False(await db.WarehouseDocumentLines.AnyAsync(x => x.DocumentId == id));
            Assert.False(await db.BatchRecords.AnyAsync(x => x.FactoryProductionBatchId == source.Id));
        }
        Assert.False(await db.BatchQrLabelRecords.AnyAsync(x => x.QrCode == "CID-LEGACY-2"));
        var confirmed = await service.FactoryExpectationAsync(id, f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.True(confirmed!.AllReceived);
        Assert.Equal(acceptedCount, Assert.Single(confirmed.Pallets).AcceptedCount);
        Assert.Equal(2 - acceptedCount, confirmed.Pallets[0].MissingCount);
        var version = await db.WarehouseDocuments.Where(x => x.Id == id).Select(x => x.Version).SingleAsync();
        await service.PostAsync(id, version, f.Actor, SystemRoles.WarehouseKeeper, default);
        Assert.Equal("Posted", (await db.WarehouseDocuments.SingleAsync(x => x.Id == id)).Status);
    }

    private sealed class ManifestResponse(PalletManifest manifest, FactoryInboundPallet? dispatch = null) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            object response = request.RequestUri!.AbsolutePath == "/api/integration/dispatches"
                ? new[] { dispatch ?? new FactoryInboundPallet(manifest.Pallet.Id, manifest.Pallet.Code, manifest.Pallet.DestinationWarehouseId!.Value,
                    manifest.Pallet.DispatchedAt, manifest.Batch.Code, manifest.Sku, manifest.ProductName, manifest.Cartons.Length, manifest.Batch.ExpirationDate) }
                : manifest;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = JsonContent.Create(response) });
        }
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
    public async Task Carton_hold_allows_only_individually_scanned_unlocked_cartons()
    {
        await using var f = await Fixture.Create();
        InventoryLockResult hold;
        await using (var db = f.Open())
        {
            var batch = await db.BatchRecords.SingleAsync();
            hold = await new InventoryLockService(new InventoryLockStore(db), TimeProvider.System).CreateAsync(
                f.Actor, SystemRoles.WarehouseKeeper, new(batch.Id, 0, InventoryLockReasons.Damaged, null, CartonCode: "C1"), default);
            Assert.Equal(1, hold.LockedQuantity);
            Assert.False(hold.RequiresResolution);
        }
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(service => service.ScanAsync(
            f.Document, "C1", 1, f.Actor, SystemRoles.WarehouseKeeper, default)));
        for (var i = 2; i <= 5; i++)
            await f.Call(service => service.ScanAsync(f.Document, "C" + i, i - 1, f.Actor, SystemRoles.WarehouseKeeper, default));
        await using var verify = f.Open();
        await new InventoryLockService(new InventoryLockStore(verify), TimeProvider.System).ReleaseAsync(
            hold.Id, f.Actor, SystemRoles.WarehouseKeeper, new(hold.Version, null), default);
        Assert.Equal("Available", (await verify.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C1")).Status);
        Assert.All(await verify.BatchQrLabelRecords.Where(l => l.QrCode != "C1").ToArrayAsync(), l => Assert.Equal("Picked", l.Status));
        Assert.Equal(5, (await verify.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
        Assert.Equal(4, await verify.WarehouseDocumentCartons.CountAsync());
        Assert.All(await verify.WarehouseDocumentCartons.ToArrayAsync(), c => Assert.Equal("Carton", c.ScanMethod));
    }

    [PalletPostgresFact]
    public async Task Pallet_code_cannot_create_a_group_inventory_hold()
    {
        await using var f = await Fixture.Create();
        await using var db = f.Open();
        var batch = await db.BatchRecords.SingleAsync();
        // A historical grouping record cannot become an operational selection again.
        db.Add(new WarehousePallet { Id = Guid.NewGuid(), WarehouseId = f.Warehouse, Code = "OLD-P1", Version = 1 });
        await db.SaveChangesAsync();
        var locks = new InventoryLockService(new InventoryLockStore(db), TimeProvider.System);
        await Assert.ThrowsAsync<FSCM.Application.Features.InventoryLocks.InventoryLockOperationException>(() => locks.CreateAsync(
            f.Actor, SystemRoles.WarehouseKeeper, new(batch.Id, 0, InventoryLockReasons.Damaged, null, PalletCode: "OLD-P1"), default));
        Assert.Empty(await db.InventoryLockRecords.ToArrayAsync());
        Assert.All(await db.BatchQrLabelRecords.ToArrayAsync(), l => Assert.Equal("Available", l.Status));
    }








    [PalletPostgresFact]
    public async Task Direct_carton_scans_preserve_individual_identity_and_require_complete_counts_before_issue()
    {
        await using var f = await Fixture.Create();
        await using (var db = f.Open())
        {
            Assert.Empty(await db.Set<WarehousePallet>().ToArrayAsync());
            var original = await db.BatchRecords.SingleAsync();
            var other = new Batch { Id = Guid.NewGuid(), WarehouseId = original.WarehouseId, ProductId = original.ProductId,
                BatchCode = "OTHER-BATCH", Quantity = 1, ProductionDate = original.ProductionDate.AddDays(-1),
                ExpirationDate = original.ExpirationDate, ExpiryStatus = "Valid", StockStatus = "InStock", Version = 1 };
            db.AddRange(other, new InventoryBalance { Id = Guid.NewGuid(), BatchId = other.Id,
                PhysicalQuantity = 1, AvailableQuantity = 1, Version = 1 },
                new BatchQrLabel { Id = Guid.NewGuid(), BatchId = other.Id, CurrentWarehouseId = f.Warehouse,
                    QrCode = "WRONG-BATCH", Quantity = 1, Status = "Available", Version = 1 });
            await db.SaveChangesAsync();
        }
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(service => service.ScanAsync(
            f.Document, "WRONG-BATCH", 1, f.Actor, SystemRoles.WarehouseKeeper, default)));
        await f.Call(service => service.ScanAsync(f.Document, "C1", 1, f.Actor, SystemRoles.WarehouseKeeper, default));
        await f.Call(service => service.ScanAsync(f.Document, "C1", 1, f.Actor, SystemRoles.WarehouseKeeper, default));
        await Assert.ThrowsAsync<PickingOperationException>(() => f.Call(service => service.PostAsync(
            f.Document, 2, f.Actor, SystemRoles.WarehouseKeeper, default)));
        await using (var afterFirst = f.Open())
        {
            Assert.Equal("C1", (await afterFirst.WarehouseDocumentCartons.SingleAsync()).CartonId);
            Assert.Equal(2, (await afterFirst.WarehouseDocuments.SingleAsync()).Version);
            Assert.Equal("Available", (await afterFirst.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C2")).Status);
        }
        for (var i = 2; i <= 4; i++)
            await f.Call(service => service.ScanAsync(f.Document, "C" + i, i, f.Actor, SystemRoles.WarehouseKeeper, default));
        await using var final = f.Open();
        Assert.Equal(new[] { "C1", "C2", "C3", "C4" }, await final.WarehouseDocumentCartons.OrderBy(c => c.CartonId).Select(c => c.CartonId).ToArrayAsync());
        Assert.All(await final.WarehouseDocumentCartons.ToArrayAsync(), c => {
            Assert.Equal("Carton", c.ScanMethod); Assert.Null(c.SourcePalletId); Assert.NotNull(c.ScannedAt);
        });
        Assert.Equal("Available", (await final.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C5")).Status);
        Assert.Equal(5, (await final.InventoryBalanceRecords.SingleAsync(b => b.ReservedQuantity == 4)).PhysicalQuantity);
    }

    [PalletPostgresFact]
    public async Task Concurrent_scans_cannot_count_the_same_physical_carton_twice()
    {
        await using var f = await Fixture.Create();
        async Task<bool> Scan()
        {
            try
            {
                await f.Call(service => service.ScanAsync(f.Document, "C1", 1, f.Actor, SystemRoles.WarehouseKeeper, default));
                return true;
            }
            catch (PickingOperationException error) when (error.Code == "conflict") { return false; }
        }
        var outcomes = await Task.WhenAll(Scan(), Scan());
        Assert.Contains(true, outcomes);
        await using var db = f.Open();
        var only = await db.WarehouseDocumentCartons.SingleAsync();
        Assert.Equal("C1", only.CartonId);
        Assert.Equal("Carton", only.ScanMethod);
        Assert.Equal(2, (await db.WarehouseDocuments.SingleAsync()).Version);
        Assert.Equal(4, await db.BatchQrLabelRecords.CountAsync(l => l.Status == "Available"));
        Assert.Equal(5, (await db.InventoryBalanceRecords.SingleAsync()).PhysicalQuantity);
    }

    [PalletPostgresFact]
    public async Task Historical_pallet_upgrade_preserves_carton_lineage_without_restoring_runtime_grants()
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
        var historical = await db.Set<WarehousePallet>().SingleAsync(p => p.Code == "PID-1");
        Assert.Equal(4, await db.BatchQrLabelRecords.CountAsync(l => l.CurrentPalletId == historical.Id));
        Assert.Null((await db.BatchQrLabelRecords.SingleAsync(l => l.QrCode == "C5")).CurrentPalletId);
        Assert.DoesNotContain("api:WarehousePallets.Move", SystemRoleGrants.For(SystemRoles.WarehouseKeeper));
        Assert.DoesNotContain("api:WarehouseDocuments.PickPallet", SystemRoleGrants.For(SystemRoles.WarehouseKeeper));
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
            db.AddRange(region, category, role, product, batch,
                new UserAccount { Id = f.Actor, FullName = "Keeper", Email = "keeper@test", Role = "WarehouseKeeper", RoleDefinition = role, IdentityProvider = "Local", IsActive = true },
                new Warehouse { Id = f.Warehouse, Code = "W1", Name = "W1", RegionId = region.Id, IsActive = true },
                new Warehouse { Id = f.OtherWarehouse, Code = "W2", Name = "W2", RegionId = region.Id, IsActive = true },
                new UserWarehouseAssignment { Id = Guid.NewGuid(), UserAccountId = f.Actor, WarehouseId = f.Warehouse, IsActive = true },
                new InventoryBalance { Id = Guid.NewGuid(), BatchId = batch.Id, PhysicalQuantity = quantity, AvailableQuantity = quantity - requested, ReservedQuantity = requested, Version = 1 },
                new WarehouseDocument { Id = f.Document, WarehouseId = f.Warehouse, DestinationWarehouseId = f.OtherWarehouse, Code = "PXK1", Kind = "Issue", Reason = "Transfer", CreatedByUserId = f.Actor, OperationKey = "doc", Status = "Open", Version = 1 },
                new WarehouseDocumentLine { Id = Guid.NewGuid(), DocumentId = f.Document, BatchId = batch.Id, BatchCode = batch.BatchCode, ProductId = product.Id, Sku = product.Sku, Quantity = requested });
            for (var i = 1; i <= quantity; i++) db.Add(new BatchQrLabel { Id = Guid.NewGuid(), BatchId = batch.Id, CurrentWarehouseId = f.Warehouse,
                QrCode = $"C{i}", Quantity = 1, Status = "Available", Version = 1 });
            await db.SaveChangesAsync();
            return f;
        }
        public async ValueTask DisposeAsync() { await using var db = Open(); await db.Database.EnsureDeletedAsync(); }
    }
}
