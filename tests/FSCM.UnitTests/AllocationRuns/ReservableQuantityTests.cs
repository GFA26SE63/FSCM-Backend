using FSCM.Application.Features.AllocationRuns;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.AllocationRuns;

[Trait("ProductionMethod", "ReservableAllocation.get_IssuableQuantity()")]
public sealed class ReservableQuantityTests
{
    [Theory, Trait("Classification", "N")]
    [InlineData("RESERVABLE-01", 100, 30, false, 70)]
    [InlineData("RESERVABLE-02", 60, 0, false, 60)]
    public void Active_locks_are_subtracted_from_available_stock_without_double_subtracting_reservations(
        string id, int available, int locked, bool alreadyReserved, int expected)
    {
        Assert.StartsWith("RESERVABLE-", id);
        Check(available, locked, alreadyReserved, expected);
    }

    [Theory, Trait("Classification", "A")]
    [InlineData("RESERVABLE-04", 60, 61, 0)]
    [InlineData("RESERVABLE-05", -1, 0, 0)]
    public void Excessive_locks_and_negative_available_stock_do_not_expose_negative_issuable_quantity(
        string id, int available, int locked, int expected)
    {
        Assert.StartsWith("RESERVABLE-", id);
        Check(available, locked, false, expected);
    }

    // RESERVABLE-03 (unused AlreadyReserved flag) and -06 (incidental null dereference)
    // were replaced by stock-accounting cases; neither represented an independent rule here.
    [Fact, Trait("CaseId", "RESERVABLE-11"), Trait("Classification", "N")]
    public void Fractional_stock_and_locks_are_subtracted_without_rounding_to_whole_units() =>
        Check(10.5m, 0.25m, false, 10.25m);

    [Fact, Trait("CaseId", "RESERVABLE-12"), Trait("Classification", "N")]
    public void Reservations_already_netted_out_of_available_stock_are_not_subtracted_again()
    {
        var balance = new InventoryBalance { PhysicalQuantity = 1000m, ReservedQuantity = 900m, AvailableQuantity = 100m };
        var subject = new ReservableAllocation(new AllocationRunAllocation { Quantity = 10m }, new Batch(), balance, false, 30m);
        Assert.Equal(70m, subject.IssuableQuantity);
        Assert.Equal((1000m, 900m, 100m), (balance.PhysicalQuantity, balance.ReservedQuantity, balance.AvailableQuantity));
    }

    [Fact, Trait("CaseId", "RESERVABLE-07"), Trait("Classification", "B")]
    public void Zero_available_stock_has_zero_issuable_quantity() => Check(0m, 0m, false, 0m);

    [Fact, Trait("CaseId", "RESERVABLE-08"), Trait("Classification", "B")]
    public void Exactly_locked_available_stock_has_zero_issuable_quantity() => Check(60m, 60m, false, 0m);

    [Fact, Trait("CaseId", "RESERVABLE-09"), Trait("Classification", "B")]
    public void Maximum_decimal_stock_does_not_overflow_when_unlocked() => Check(decimal.MaxValue, 0m, false, decimal.MaxValue);

    [Fact, Trait("CaseId", "RESERVABLE-10"), Trait("Classification", "B")]
    public void The_smallest_positive_decimal_quantity_is_preserved() =>
        Check(0.0000000000000000000000000001m, 0m, false, 0.0000000000000000000000000001m);

    private static void Check(decimal available, decimal locked, bool alreadyReserved, decimal expected)
    {
        var reserved = available == decimal.MaxValue || available is > 0m and < 1m ? 0m : 20m;
        var physical = available + reserved;
        var balance = new InventoryBalance { AvailableQuantity = available, ReservedQuantity = reserved, PhysicalQuantity = physical };
        var allocation = new AllocationRunAllocation { Quantity = 10m };
        var subject = new ReservableAllocation(allocation, new Batch(), balance, alreadyReserved, locked);
        Assert.Equal(expected, subject.IssuableQuantity);
        Assert.Equal(available, balance.AvailableQuantity);
        Assert.Equal(reserved, balance.ReservedQuantity);
        Assert.Equal(physical, balance.PhysicalQuantity);
        Assert.Equal(10m, allocation.Quantity);
        Assert.Equal(alreadyReserved, subject.AlreadyReserved);
    }
}
