using FSCM.Application.Features.Picking;

namespace FSCM.UnitTests.Picking;

public sealed class PalletPickSelectionTests
{
    private static readonly string[] Contents = Enumerable.Range(1, 50).Select(i => $"C{i:000}").ToArray();

    [Fact]
    public void Negative_picking_selects_exact_complement_of_retained_scans()
    {
        var selected = PalletPickSelection.Select(Contents, "Negative", 40, Contents.Take(10).ToArray());
        Assert.Equal(Contents.Skip(10), selected);
    }

    [Fact]
    public void Full_picking_selects_every_carton()
        => Assert.Equal(Contents, PalletPickSelection.Select(Contents, "Full", 50, []));

    [Theory]
    [InlineData("Full", 40, "")]
    [InlineData("Full", 50, "C001")]
    [InlineData("Negative", 49, "C001,C001")]
    [InlineData("Negative", 49, "OTHER")]
    [InlineData("Negative", 48, "C001")]
    [InlineData("Negative", 50, "")]
    [InlineData("QuantityOnly", 50, "")]
    public void Invalid_or_ambiguous_selections_are_rejected(string mode, int quantity, string excluded)
        => Assert.Throws<PickingOperationException>(() => PalletPickSelection.Select(Contents, mode, quantity,
            excluded.Length == 0 ? [] : excluded.Split(',')));
}
