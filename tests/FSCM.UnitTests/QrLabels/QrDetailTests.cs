using FSCM.Application.Features.QrLabels;
using FSCM.Domain.Authorization;
using FSCM.Domain.Entities;
using static FSCM.UnitTests.QrLabels.QrFixture;
namespace FSCM.UnitTests.QrLabels;

[Trait("ProductionMethod", "QrLabelService.GetAsync(string qrCode, Guid userId, string role, CancellationToken cancellationToken)")]
public sealed class QrDetailTests
{
    private static Task<QrLabelDetailResult> Read(QrFixture f, string code = "TEM-001000") => f.Service.GetAsync(code, Actor, SystemRoles.WarehouseKeeper, f.Token);
    private static void NoWrites(QrFixture f) { f.NoWrites(); Assert.Empty(f.Renderer.Payloads); }
    [Fact, Trait("CaseId", "QR-DETAIL-01"), Trait("Classification", "N")]
    public async Task Root_detail_maps_the_label_lineage_and_event_fields()
    {
        using var f = new QrFixture(); var ev = f.Existing("generated-01", "Generated"); ev.FromStatus = ""; ev.OccurredAt = Now.AddDays(-1); var result = await Read(f); f.Detail(result.Label); f.Detail(Assert.Single(result.Lineage)); Assert.Equal(new QrLabelEventResult(ev.Id, "generated-01", "Generated", WarehouseId, "WH-01", "", "Available", 4, null, null, Actor, Now.AddDays(-1), Id), Assert.Single(result.Events)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-02"), Trait("Classification", "N")]
    public async Task Child_detail_queries_the_ancestor_root_and_returns_the_whole_family()
    {
        using var f = new QrFixture(); f.Row.Status = "Split"; f.Row.Version = 3; f.Row.InvalidatedAt = Now.AddMinutes(-30);
        var childId = Guid.Parse("ba000000-0000-0000-0000-000000000060"); var replacementId = Guid.Parse("ba000000-0000-0000-0000-000000000061");
        f.Store.Labels.Add(new() { Id = childId, BatchId = BatchId, CurrentWarehouseId = WarehouseId, GoodsReceiptId = ReceiptId, ParentLabelId = Id, RootLabelId = Id, QrCode = "TEM-001001", Quantity = 1, Status = "Available", Version = 1, GeneratedAt = Now.AddMinutes(-30), UpdatedAt = Now.AddMinutes(-30) });
        f.Store.Labels.Add(new() { Id = replacementId, BatchId = BatchId, CurrentWarehouseId = WarehouseId, GoodsReceiptId = ReceiptId, ParentLabelId = Id, RootLabelId = Id, QrCode = "TEM-001002", Quantity = 3, Status = "Available", Version = 1, GeneratedAt = Now.AddMinutes(-30), UpdatedAt = Now.AddMinutes(-30) });
        f.Store.Events.Add(new() { Id = Guid.NewGuid(), BatchQrLabelId = childId, WarehouseId = WarehouseId, PerformedByUserId = Actor, OperationKey = "split-01", EventType = "Split", FromStatus = "Available", ToStatus = "Available", Quantity = 1, ReferenceCode = "TEM-001000", OccurredAt = Now.AddMinutes(-30) });
        var result = await Read(f, " tem-001001 "); Assert.Equal(childId, result.Label.Id); Assert.Equal(Id, result.Label.ParentLabelId); Assert.Equal(Id, result.Label.RootLabelId); Assert.Equal("TEM-001000", result.Label.RootQrCode); Assert.Equal(new[] { "TEM-001000", "TEM-001001", "TEM-001002" }, result.Lineage.Select(l => l.QrCode)); var ev = Assert.Single(result.Events); Assert.Equal(childId, ev.LabelId); Assert.Equal("Split", ev.EventType); Assert.Equal(1m, ev.Quantity); Assert.Contains(f.Store.Calls, c => c.Method == "ListLineageAsync" && Equals(c.Argument, Id)); Assert.Contains(f.Store.Calls, c => c.Method == "ListEventsAsync" && Equals(c.Argument, Id)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-03"), Trait("Classification", "N")]
    public async Task Legacy_rootless_label_uses_its_own_id_for_history_lookup()
    {
        using var f = new QrFixture(); f.Row.RootLabelId = null; var result = await Read(f); f.Detail(result.Label); Assert.Equal(Id, Assert.Single(result.Lineage).RootLabelId); Assert.Contains(f.Store.Calls, c => c.Method == "ListLineageAsync" && Equals(c.Argument, Id)); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-04"), Trait("Classification", "A")]
    public async Task Unknown_label_is_reported_before_history_queries()
    {
        using var f = new QrFixture(); await f.Error(() => Read(f, "TEM-OTHER"), "not_found", "QR label was not found."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListLineageAsync");
    }

    [Fact, Trait("CaseId", "QR-DETAIL-05"), Trait("Classification", "A")]
    public async Task Keeper_without_warehouse_scope_cannot_read_lineage()
    {
        using var f = new QrFixture(); f.Store.Accessible = false; await f.Error(() => Read(f), "forbidden", "You are not assigned to this warehouse."); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListEventsAsync");
    }

    [Fact, Trait("CaseId", "QR-DETAIL-06"), Trait("Classification", "A")]
    public async Task Label_lookup_failure_is_propagated()
    {
        using var f = new QrFixture(); var error = new IOException("QR lookup unavailable"); f.Store.FailingMethod = "FindByCodeAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-07"), Trait("Classification", "A")]
    public async Task Lineage_failure_stops_before_event_lookup()
    {
        using var f = new QrFixture(); var error = new IOException("lineage unavailable"); f.Store.FailingMethod = "ListLineageAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "ListEventsAsync"); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-08"), Trait("Classification", "A")]
    public async Task Event_lookup_failure_is_propagated_without_partial_detail()
    {
        using var f = new QrFixture(); var error = new IOException("QR events unavailable"); f.Store.FailingMethod = "ListEventsAsync"; f.Store.Failure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => Read(f))); NoWrites(f);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-09"), Trait("Classification", "B")]
    public async Task Blank_code_is_rejected_before_store_access()
    {
        using var f = new QrFixture(); await f.Error(() => Read(f, " "), "validation_error", "QR code is required."); Assert.Empty(f.Store.Calls);
    }

    [Fact, Trait("CaseId", "QR-DETAIL-10"), Trait("Classification", "B")]
    public async Task Label_without_recorded_events_returns_an_empty_history()
    {
        using var f = new QrFixture(); var result = await Read(f); f.Detail(result.Label); Assert.Single(result.Lineage); Assert.Empty(result.Events); NoWrites(f);
    }

}
