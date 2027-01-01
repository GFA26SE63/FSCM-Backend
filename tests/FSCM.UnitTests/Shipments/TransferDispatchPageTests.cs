using FSCM.Application.Features.Shipments;
using FSCM.Domain.Entities;
namespace FSCM.UnitTests.Shipments;
[Trait("ProductionMethod", "ShipmentDispatchReadService.TransferPageAsync(TransferDispatchPageInput input, IQueryable<WarehouseTransfer> transfers, CancellationToken ct)")]
public sealed class TransferDispatchPageTests
{
    private static readonly Guid Actor = Guid.Parse("ce100000-0000-0000-0000-000000000001");
    private static async Task Read(TransferDispatchPageInput input)
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var query = Array.Empty<WarehouseTransfer>().AsQueryable();
        var result = await new ShipmentDispatchReadService(store).TransferPageAsync(input, query, token.Token);
        Assert.Same(store.TransferResult, result); Assert.Empty(result.Rows); Assert.Equal(0, result.TotalCount); Assert.Equal(input.Page, result.Page);
        var call = Assert.Single(store.Calls); Assert.Equal("Transfer", call.Method); Assert.Equal(input, call.Input); Assert.Equal(token.Token, call.Token);
        Assert.Null(call.Actor); Assert.Null(call.Role); Assert.Same(query, call.Query);
    }
    private static async Task Invalid(TransferDispatchPageInput input)
    {
        using var token = new CancellationTokenSource(); var store = new DispatchReadStoreSpy(); var query = Array.Empty<WarehouseTransfer>().AsQueryable();
        var error = await Assert.ThrowsAsync<ShipmentOperationException>(async () => await new ShipmentDispatchReadService(store).TransferPageAsync(input, query, token.Token));
        Assert.Equal("validation_error", error.Code); Assert.Equal("Invalid transfer dispatch page or search.", error.Message); Assert.Empty(store.Calls);
    }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-01"), Trait("Classification", "N")]
    public async Task Current_page_preserves_all_selected_filters_and_provider_result()
    { await Read(new(false, Search: "DC-270111-01", SourceWarehouseId: Actor, DestinationWarehouseId: Guid.Parse("ce100000-0000-0000-0000-000000000002"), Status: TransferDispatchFilter.Requested)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-02"), Trait("Classification", "N")]
    public async Task History_and_oldest_ordering_are_forwarded_without_rewriting()
    { await Read(new(true, Page: 7, Oldest: true)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-03"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_after_forwarding_the_exact_request()
    { using var token = new CancellationTokenSource(); var error = new IOException("dispatch page unavailable"); var store = new DispatchReadStoreSpy { Failure = error }; var input = new TransferDispatchPageInput(false); var query = Array.Empty<WarehouseTransfer>().AsQueryable();
        Assert.Same(error, await Assert.ThrowsAsync<IOException>(async () => await new ShipmentDispatchReadService(store).TransferPageAsync(input, query, token.Token))); var call = Assert.Single(store.Calls); Assert.Equal(input, call.Input); Assert.Equal(token.Token, call.Token); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-04"), Trait("Classification", "B")]
    public async Task Page_zero_is_rejected_before_provider_access()
    { await Invalid(new(false, Page: 0)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-05"), Trait("Classification", "B")]
    public async Task Minimum_page_size_one_is_forwarded()
    { await Read(new(false, Size: 1)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-06"), Trait("Classification", "B")]
    public async Task Maximum_page_size_50_is_forwarded()
    { await Read(new(false, Size: 50)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-07"), Trait("Classification", "B")]
    public async Task Page_size_zero_is_rejected()
    { await Invalid(new(false, Size: 0)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-08"), Trait("Classification", "B")]
    public async Task Page_size_51_is_rejected()
    { await Invalid(new(false, Size: 51)); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-09"), Trait("Classification", "B")]
    public async Task Search_at_200_characters_is_forwarded_without_truncation()
    { await Read(new(false, Search: new string('s', 200))); }
    [Fact, Trait("CaseId", "DISPATCH-TRANSFER-PAGE-10"), Trait("Classification", "B")]
    public async Task Search_at_201_characters_is_rejected()
    { await Invalid(new(false, Search: new string('s', 201))); }
}
