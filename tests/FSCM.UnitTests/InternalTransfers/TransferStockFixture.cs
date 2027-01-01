using FSCM.Application.Features.InternalTransfers;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.InternalTransfers.TransferFixture;

namespace FSCM.UnitTests.InternalTransfers;

internal static class TransferStockFixture
{
    internal static readonly Guid LabelId = Guid.Parse("b7000000-0000-0000-0000-000000000010");
    internal static readonly Guid DriverId = Guid.Parse("b7000000-0000-0000-0000-000000000012");
    internal static readonly Guid VehicleId = Guid.Parse("b7000000-0000-0000-0000-000000000013");
    internal static TransferFixture ForDispatch()
    {
        var f = new TransferFixture(); f.Seed("Approved", 2);
        f.Store.Driver = new() { Id = DriverId, WarehouseId = SourceId, Code = "DRV-10", FullName = "Transfer driver", Phone = "0901234567", LicenseNumber = "LIC01", IsActive = true };
        f.Store.Vehicle = new() { Id = VehicleId, WarehouseId = SourceId, PlateNumber = "51C-12345", VehicleType = "Truck", Capacity = 20, IsActive = true };
        f.Store.Labels.Add(new() { Id = LabelId, BatchId = NearId, CurrentWarehouseId = SourceId, CurrentPalletId = Guid.Parse("b7000000-0000-0000-0000-000000000011"), QrCode = "QR01", Quantity = 5, Status = "Available", Version = 4, GeneratedAt = Now.AddDays(-1), UpdatedAt = Now.AddHours(-1) });
        return f;
    }
    internal static TransferFixture ForReceipt()
    {
        var f = ForDispatch(); f.Row.Status = "InTransit"; f.Row.Version = 3; f.Row.DispatchedAt = Now.AddMinutes(-30); f.Row.UpdatedAt = Now.AddMinutes(-30); f.Row.DriverId = DriverId; f.Row.VehicleId = VehicleId; f.Row.DriverCodeSnapshot = "DRV-10"; f.Row.DriverNameSnapshot = "Transfer driver"; f.Row.PlateNumberSnapshot = "51C-12345"; f.Row.AssignedAt = Now.AddMinutes(-30);
        f.Item.Status = "InTransit"; f.Item.DispatchedQuantity = 5; f.Item.UpdatedAt = Now.AddMinutes(-30);
        var label = f.Store.Labels[0]; label.Status = "InTransit"; label.CurrentPalletId = null; label.Version = 5; label.UpdatedAt = Now.AddMinutes(-30);
        var link = new WarehouseTransferLabel { Id = Guid.Parse("b7000000-0000-0000-0000-000000000014"), WarehouseTransferItemId = f.Item.Id, BatchQrLabelId = label.Id, Quantity = 5, DispatchedAt = Now.AddMinutes(-30) };
        var item = f.Store.View!.Items.Single(); f.Store.View = f.Store.View with { Items = [item with { Labels = [new(link, label)] }] };
        var source = f.Store.Inventory[0]; source.Batch.Quantity = 5; source.Batch.Version = 3; source.Balance.PhysicalQuantity = 5; source.Balance.AvailableQuantity = 5; source.Balance.Version = 3;
        return f;
    }
}
