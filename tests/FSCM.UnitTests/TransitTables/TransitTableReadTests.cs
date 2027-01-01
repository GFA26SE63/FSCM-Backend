using FSCM.Application.Features.TransitTables;
namespace FSCM.UnitTests.TransitTables;

internal static class TransitReadAssertions
{
    internal static void Result(TransitFixture f, TransitTableResult result, bool active = true)
    {
        Assert.Equal(TransitFixture.TableId, result.Id); Assert.Equal(3, result.Version); Assert.Equal(2000, result.MaxServingDistanceMeters); Assert.Equal(TransitFixture.Now.AddDays(-3), result.EffectiveFrom); Assert.Equal(active, result.IsActive); Assert.Equal("original", result.Note); Assert.Equal(TransitFixture.Actor, result.CreatedByUserId); Assert.Equal(TransitFixture.Now.AddDays(-5), result.CreatedAt); Assert.Equal(TransitFixture.Now.AddDays(-4), result.UpdatedAt);
        Assert.Collection(result.Bands, b => { Assert.Equal((0, 1000, 10, 20, 100m), (b.MinDistanceMeters, b.MaxDistanceMeters, b.HandlingMinutes, b.TransitMinutes, b.EstimatedCostAmount)); Assert.Equal(f.Store.Bands[0].Id, b.Id); }, b => { Assert.Equal((1000, 2000, 15, 40, 200m), (b.MinDistanceMeters, b.MaxDistanceMeters, b.HandlingMinutes, b.TransitMinutes, b.EstimatedCostAmount)); Assert.Equal(f.Store.Bands[1].Id, b.Id); });
        Assert.Equal(0, f.Store.Saves); Assert.Empty(f.Store.Added); Assert.Empty(f.Store.AddedBands); Assert.Empty(f.Store.Audits); f.Tokens();
    }
}
// Three observable lookup outcomes; no input-range or boundary rule is introduced for these readers.
[Trait("ProductionMethod", "TransitTableService.GetCurrentAsync(CancellationToken cancellationToken)")]
public sealed class TransitCurrentReadTests
{
    [Fact, Trait("CaseId", "TRANSIT-CURRENT-01"), Trait("Classification", "N")]
    public async Task Published_current_table_maps_metadata_and_bands_without_writes()
    { using var f = new TransitFixture(); f.Seed(); var result = await f.Service.GetCurrentAsync(f.Token); TransitReadAssertions.Result(f, result); Assert.Null(result.EffectiveTo); Assert.Equal("FindCurrentAsync", Assert.Single(f.Store.Calls).Method); }
    [Fact, Trait("CaseId", "TRANSIT-CURRENT-02"), Trait("Classification", "A")]
    public async Task Missing_current_table_is_reported_with_the_current_contract()
    { using var f = new TransitFixture(); var error = await Assert.ThrowsAsync<TransitTableOperationException>(() => f.Service.GetCurrentAsync(f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("No transit table has been published yet.", error.Message); Assert.Equal("FindCurrentAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); f.Tokens(); }
    [Fact, Trait("CaseId", "TRANSIT-CURRENT-03"), Trait("Classification", "A")]
    public async Task Provider_failure_is_propagated_without_writes()
    { using var f = new TransitFixture(); var error = new IOException("current transit unavailable"); f.Store.CurrentReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetCurrentAsync(f.Token))); Assert.Equal("FindCurrentAsync", Assert.Single(f.Store.Calls).Method); Assert.Equal(0, f.Store.Saves); f.Tokens(); }
}
[Trait("ProductionMethod", "TransitTableService.GetVersionAsync(int version, CancellationToken cancellationToken)")]
public sealed class TransitVersionReadTests
{
    [Fact, Trait("CaseId", "TRANSIT-VERSION-01"), Trait("Classification", "N")]
    public async Task Historical_inactive_version_is_read_without_current_table_filtering()
    { using var f = new TransitFixture(); f.Seed(active: false, to: TransitFixture.Now.AddDays(-1)); var result = await f.Service.GetVersionAsync(3, f.Token); TransitReadAssertions.Result(f, result, false); Assert.Equal(TransitFixture.Now.AddDays(-1), result.EffectiveTo); Assert.Equal(3, Assert.Single(f.Store.Calls).Argument); }
    [Fact, Trait("CaseId", "TRANSIT-VERSION-02"), Trait("Classification", "A")]
    public async Task Unknown_version_is_reported_without_inventing_range_validation()
    { using var f = new TransitFixture(); var error = await Assert.ThrowsAsync<TransitTableOperationException>(() => f.Service.GetVersionAsync(99, f.Token)); Assert.Equal("not_found", error.Code); Assert.Equal("Transit table version 99 was not found.", error.Message); Assert.Equal(99, Assert.Single(f.Store.Calls).Argument); Assert.Equal(0, f.Store.Saves); f.Tokens(); }
    [Fact, Trait("CaseId", "TRANSIT-VERSION-03"), Trait("Classification", "A")]
    public async Task Version_provider_failure_is_propagated_without_writes()
    { using var f = new TransitFixture(); var error = new IOException("transit history unavailable"); f.Store.VersionReadFailure = error; Assert.Same(error, await Assert.ThrowsAsync<IOException>(() => f.Service.GetVersionAsync(3, f.Token))); Assert.Equal(3, Assert.Single(f.Store.Calls).Argument); Assert.Equal(0, f.Store.Saves); f.Tokens(); }
}
