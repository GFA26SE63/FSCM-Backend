namespace FSCM.UnitTests.WarehouseConfiguration;

internal static class ReasonReaderFixture
{
    internal static string[] MaximumLabels(int count) => Enumerable.Range(0, count)
        .Select(i => new string('x', 97) + i.ToString("D3", System.Globalization.CultureInfo.InvariantCulture)).ToArray();

    internal static void Calls(ConfigurationReadStore store, CancellationToken ct, params string[] keys)
    {
        Assert.Equal(keys, store.Calls.Select(c => c.Key));
        Assert.All(store.Calls, call => Assert.Equal(ct, call.Token));
    }
}
