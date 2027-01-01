using FSCM.Application.Features.Loyalty;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Loyalty;

// Replaces the mixed Get/List workflow and substring-only invoice rows. Completion
// assessments now belong to OrderCompletionAssessmentTests; the old completion/accrual
// workflow is removed because its concrete collaborator prevents isolated unit coverage.

[Trait("ProductionMethod", "LoyaltyCardService.GetAsync(Guid actorUserId, string actorRole, Guid? requestedRetailerId, CancellationToken cancellationToken)")]
public sealed class LoyaltyCardGetTests
{
    [Fact, Trait("CaseId", "CARD-GET-01"), Trait("Classification", "N")]
    public async Task The_card_projects_identity_wallet_programs_and_separate_ledger_totals()
    {
        using var f = new CardFixture();
        f.Ledger(CardFixture.Entry("PendingEarn", 7), CardFixture.Entry("Pending", 2),
            CardFixture.Entry("PendingEarnCancelled", -3), CardFixture.Entry("Expired", -4),
            CardFixture.Entry("Expired", -2), CardFixture.Entry("Earned", 100));
        var program = new LoyaltyProgram { Id = CardFixture.Program, Code = "LP-001", Name = "Thành viên",
            SpendAmountPerPoint = 100.25m, IsActive = true, StartAt = CardFixture.Now.AddDays(-2), EndAt = CardFixture.Now.AddDays(5) };
        f.Store.Data = f.Store.Data with { EligiblePrograms = [program] };
        var result = await f.Get();
        Assert.Equal(CardFixture.Retailer, result.RetailerId);
        Assert.Equal("RET-001", result.RetailerCode); Assert.Equal("Điểm bán", result.RetailerName);
        Assert.Equal(CardFixture.Program, result.ProgramId);
        Assert.Equal("LP-001", result.ProgramCode); Assert.Equal("Thành viên", result.ProgramName);
        Assert.Equal((12, 3, 6, 6), (result.AvailablePoints, result.HeldPoints, result.PendingPoints, result.ExpiredPoints));
        Assert.Null(result.PointsExpireAt); Assert.Equal(f.Store.Data.Ledger, result.Ledger);
        Assert.Equal(new LoyaltyCardProgram(CardFixture.Program, "LP-001", "Thành viên", 100.25m, true,
            CardFixture.Now.AddDays(-2), CardFixture.Now.AddDays(5), null), Assert.Single(result.EligiblePrograms));
        f.NoOrderReads();
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-02"), Trait("Classification", "N")]
    public async Task Current_completion_reason_preserves_the_historical_note_and_source_entry()
    {
        using var f = new CardFixture();
        var original = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(original);
        f.Completion.Views[CardFixture.Order] = CardFixture.View(CardFixture.Order);
        var result = await f.Get();
        Assert.Equal(original with { CurrentReason = "Đã đủ điều kiện hoàn tất, đang chờ hệ thống xử lý." }, Assert.Single(result.Ledger));
        Assert.Null(original.CurrentReason); Assert.Equal(7, result.PendingPoints);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Completion.Reads));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-03"), Trait("Classification", "N")]
    public async Task An_earned_row_takes_precedence_over_a_pending_rows_current_reason()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order);
        var earned = CardFixture.Entry("Earned", 7, CardFixture.Order); f.Ledger(pending, earned);
        var result = await f.Get();
        Assert.Collection(result.Ledger,
            row => Assert.Equal(pending with { CurrentReason = "Đơn đã được cộng điểm." }, row),
            row => Assert.Equal(earned, row));
        f.NoOrderReads();
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-04"), Trait("Classification", "N")]
    public async Task Receipt_invoice_reason_uses_the_invoice_gate_even_with_an_open_claim()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        f.Accrual.Views[CardFixture.Order] = CardFixture.Invoice(false, true);
        var result = await f.Get();
        Assert.Equal(pending with { CurrentReason = "Chờ chốt các phần giao và lập hóa đơn cho đợt giao." }, Assert.Single(result.Ledger));
        Assert.Empty(f.Completion.Reads);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-05"), Trait("Classification", "A")]
    public async Task A_card_store_authorization_failure_does_not_read_orders()
    {
        using var f = new CardFixture();
        var failure = LoyaltyOperationException.Forbidden("Retailer outside actor scope."); f.Store.Failure = failure;
        var error = await Assert.ThrowsAsync<LoyaltyOperationException>(() => f.Get());
        Assert.Same(failure, error); Assert.Equal("forbidden", error.Code); f.NoOrderReads();
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-06"), Trait("Classification", "A")]
    public async Task A_completion_lookup_failure_preserves_the_source_ledger()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        var failure = new InvalidOperationException("completion store unavailable"); f.Completion.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Get()));
        Assert.Same(pending, Assert.Single(f.Store.Data.Ledger)); Assert.Null(pending.CurrentReason);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Completion.Reads));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-07"), Trait("Classification", "A")]
    public async Task An_invoice_lookup_failure_is_not_hidden_by_a_completion_fallback()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        var failure = new InvalidOperationException("invoice lookup unavailable"); f.Accrual.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.Get()));
        Assert.Null(pending.CurrentReason); Assert.Empty(f.Completion.Reads);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-08"), Trait("Classification", "B")]
    public async Task No_wallet_program_or_ledger_produces_zero_totals()
    {
        using var f = new CardFixture();
        f.Store.Data = f.Store.Data with { Balance = null, Program = null };
        var result = await f.Get();
        Assert.Equal(CardFixture.Retailer, result.RetailerId);
        Assert.Equal((0, 0, 0, 0), (result.AvailablePoints, result.HeldPoints, result.PendingPoints, result.ExpiredPoints));
        Assert.Null(result.ProgramId); Assert.Null(result.ProgramCode); Assert.Null(result.ProgramName);
        Assert.Empty(result.Ledger); Assert.Empty(result.EligiblePrograms); f.NoOrderReads();
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-09"), Trait("Classification", "B")]
    public async Task Exact_cancellation_reports_zero_pending_without_order_queries()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order);
        var cancelled = CardFixture.Entry("PendingEarnCancelled", -7, CardFixture.Order); f.Ledger(pending, cancelled);
        var result = await f.Get();
        Assert.Equal(0, result.PendingPoints);
        Assert.Collection(result.Ledger,
            row => Assert.Equal(pending with { CurrentReason = "Điểm chờ của đơn đã được hủy." }, row),
            row => Assert.Equal(cancelled, row)); f.NoOrderReads();
        f.GetWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-GET-10"), Trait("Classification", "B")]
    public async Task Negative_pending_is_clamped_while_a_negative_wallet_is_preserved()
    {
        using var f = new CardFixture();
        f.Ledger(CardFixture.Entry("PendingEarnCancelled", -2)); f.Store.Data.Balance!.CurrentPoints = -3;
        var result = await f.Get();
        Assert.Equal(0, result.PendingPoints); Assert.Equal(-3, result.AvailablePoints);
        Assert.Equal(f.Store.Data.Ledger, result.Ledger); f.NoOrderReads();
        f.GetWasScoped();
    }

}

[Trait("ProductionMethod", "LoyaltyCardService.ListAsync(Guid actorUserId, string actorRole, CancellationToken cancellationToken)")]
public sealed class LoyaltyCardListTests
{
    [Fact, Trait("CaseId", "CARD-LIST-01"), Trait("Classification", "N")]
    public async Task Cards_preserve_store_order_and_keep_wallets_and_totals_per_retailer()
    {
        using var f = new CardFixture();
        var first = f.Store.Data with { Ledger = [CardFixture.Entry("PendingEarn", 5)] };
        var secondId = Guid.Parse("41000000-0000-0000-0000-000000000002");
        var second = new LoyaltyCardData(new Retailer { Id = secondId, Code = "RET-002", Name = "Điểm bán 2" },
            new RetailerLoyalty { CurrentPoints = 25, HeldPoints = 4 }, null, [CardFixture.Entry("Expired", -8)]);
        f.Store.Rows = [first, second];
        var result = (await f.List()).ToArray();
        Assert.Equal(2, result.Length);
        Assert.Equal((CardFixture.Retailer, "RET-001", "Điểm bán", 12, 3, 5, 0),
            (result[0].RetailerId, result[0].RetailerCode, result[0].RetailerName, result[0].AvailablePoints, result[0].HeldPoints, result[0].PendingPoints, result[0].ExpiredPoints));
        Assert.Equal(CardFixture.Program, result[0].ProgramId);
        Assert.Equal((secondId, "RET-002", "Điểm bán 2", 25, 4, 0, 8),
            (result[1].RetailerId, result[1].RetailerCode, result[1].RetailerName, result[1].AvailablePoints, result[1].HeldPoints, result[1].PendingPoints, result[1].ExpiredPoints));
        Assert.Null(result[1].ProgramId);
        Assert.Equal(first.Ledger, result[0].Ledger); Assert.Equal(second.Ledger, result[1].Ledger); f.NoOrderReads();
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-02"), Trait("Classification", "N")]
    public async Task Multiple_pending_rows_for_one_order_use_one_lookup_and_preserve_ledger_order()
    {
        using var f = new CardFixture();
        var first = CardFixture.Entry("PendingEarn", 3, CardFixture.Order);
        var second = CardFixture.Entry("Pending", 4, CardFixture.Order); f.Ledger(first, second);
        f.Completion.Views[CardFixture.Order] = CardFixture.View(CardFixture.Order) with { PaymentSettled = false };
        var result = Assert.Single(await f.List());
        Assert.Equal(7, result.PendingPoints);
        Assert.Collection(result.Ledger,
            row => Assert.Equal(first with { CurrentReason = "Chờ thanh toán đủ giá trị đơn." }, row),
            row => Assert.Equal(second with { CurrentReason = "Chờ thanh toán đủ giá trị đơn." }, row));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Completion.Reads));
        Assert.Null(first.CurrentReason); Assert.Null(second.CurrentReason);
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-03"), Trait("Classification", "N")]
    public async Task A_paid_invoice_reports_ready_despite_a_claim_and_incomplete_order()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        f.Accrual.Views[CardFixture.Order] = CardFixture.Invoice(true, true);
        var result = Assert.Single(await f.List());
        Assert.Equal(pending with { CurrentReason = "Hóa đơn đã thanh toán đủ, đang chờ ghi nhận cộng điểm." }, Assert.Single(result.Ledger));
        Assert.Equal(7, result.PendingPoints); Assert.Empty(f.Completion.Reads);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-04"), Trait("Classification", "N")]
    public async Task A_missing_source_order_keeps_its_historical_pending_ledger()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        var result = Assert.Single(await f.List());
        Assert.Equal(pending with { CurrentReason = "Không tìm thấy đơn nguồn." }, Assert.Single(result.Ledger));
        Assert.Equal(7, result.PendingPoints);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Completion.Reads));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-05"), Trait("Classification", "A")]
    public async Task A_list_scope_failure_does_not_read_orders()
    {
        using var f = new CardFixture();
        var failure = LoyaltyOperationException.Forbidden("Admin scope required."); f.Store.Failure = failure;
        var error = await Assert.ThrowsAsync<LoyaltyOperationException>(() => f.List());
        Assert.Same(failure, error); Assert.Equal("forbidden", error.Code); f.NoOrderReads();
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-06"), Trait("Classification", "A")]
    public async Task A_completion_lookup_failure_does_not_mutate_source_entries()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        var failure = new InvalidOperationException("completion unavailable"); f.Completion.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.List()));
        Assert.Same(pending, Assert.Single(f.Store.Data.Ledger)); Assert.Null(pending.CurrentReason);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Completion.Reads));
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-07"), Trait("Classification", "A")]
    public async Task An_invoice_lookup_failure_does_not_fall_back_to_another_gate()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("PendingEarn", 7, CardFixture.Order); f.Ledger(pending);
        var failure = new InvalidOperationException("invoice unavailable"); f.Accrual.Failure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => f.List()));
        Assert.Null(pending.CurrentReason); Assert.Empty(f.Completion.Reads);
        Assert.Equal((CardFixture.Order, f.Token), Assert.Single(f.Accrual.Reads));
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-08"), Trait("Classification", "B")]
    public async Task An_empty_scoped_list_has_no_cards_or_order_queries()
    {
        using var f = new CardFixture();
        f.Store.Rows = [];
        Assert.Empty(await f.List()); f.NoOrderReads();
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-09"), Trait("Classification", "B")]
    public async Task An_exact_pending_cancellation_needs_no_order_lookup()
    {
        using var f = new CardFixture();
        var pending = CardFixture.Entry("Pending", 7, CardFixture.Order);
        var cancelled = CardFixture.Entry("PendingEarnCancelled", -7, CardFixture.Order); f.Ledger(pending, cancelled);
        var result = Assert.Single(await f.List()); Assert.Equal(0, result.PendingPoints);
        Assert.Collection(result.Ledger,
            row => Assert.Equal(pending with { CurrentReason = "Điểm chờ của đơn đã được hủy." }, row),
            row => Assert.Equal(cancelled, row)); f.NoOrderReads();
        f.ListWasScoped();
    }

    [Fact, Trait("CaseId", "CARD-LIST-10"), Trait("Classification", "B")]
    public async Task No_wallet_preserves_negative_pending_history_but_displays_zero()
    {
        using var f = new CardFixture();
        f.Ledger(CardFixture.Entry("PendingEarnCancelled", -2));
        f.Store.Rows = [f.Store.Data with { Balance = null, Program = null }];
        var result = Assert.Single(await f.List());
        Assert.Equal((0, 0, 0, 0), (result.AvailablePoints, result.HeldPoints, result.PendingPoints, result.ExpiredPoints));
        Assert.Null(result.ProgramId); Assert.Empty(result.EligiblePrograms);
        Assert.Equal(f.Store.Data.Ledger, result.Ledger); f.NoOrderReads();
        f.ListWasScoped();
    }

}
