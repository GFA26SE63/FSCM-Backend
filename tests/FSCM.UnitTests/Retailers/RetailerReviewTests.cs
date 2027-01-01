using FSCM.Application.Features.Retailers;
using static FSCM.UnitTests.Retailers.RetailerFixture;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerService.ReviewAsync(Guid retailerId, Guid reviewerUserId, bool approve, int? creditTermDays, decimal? creditLimit, string? reason, CancellationToken cancellationToken)")]
public sealed class RetailerReviewTests
{
    [Fact, Trait("CaseId", "RETAILER-REVIEW-01"), Trait("Classification", "N")]
    public async Task Approval_with_an_existing_link_preserves_the_inactive_account_and_assigns_the_sales_owner()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); f.Row.UserAccountId = AccountId; f.Reviewed(await f.Review()); Assert.Equal(Now.AddDays(-3), f.Store.Accounts.Single().UpdatedAt); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "FindUnassignedRetailerAccountsAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-02"), Trait("Classification", "N")]
    public async Task Single_unassigned_inactive_account_is_reused_and_notified_after_the_first_save()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); var originalRole = f.Store.Accounts.Single().RoleDefinitionId; f.Reviewed(await f.Review(), reused: true); Assert.Equal(originalRole, f.Store.Accounts.Single().RoleDefinitionId); Assert.Equal("0901234567", Assert.Single(f.Email.Sent).Email.Phone);
        Assert.Equal(("contact@example.test", "0901234567"), f.Store.Calls.Single(c => c.Method == "FindUnassignedRetailerAccountsAsync").Argument);
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-03"), Trait("Classification", "N")]
    public async Task Rejection_keeps_the_declaration_code_and_does_not_create_or_notify_an_account()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); f.Reviewed(await f.Review(false), false); Assert.NotNull(f.Store.Contact); Assert.DoesNotContain(f.Store.Calls, c => c.Method == "NextBusinessCodeAsync");
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-04"), Trait("Classification", "A")]
    public async Task Missing_retailer_is_reported_before_review_validation()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); f.Store.Row = null; await f.Error(() => f.Review(), "not_found", "Retailer was not found.");
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-05"), Trait("Classification", "A")]
    public async Task Draft_declaration_cannot_be_reviewed()
    {
        using var f = new RetailerFixture(RetailerStatuses.Draft); await f.Error(() => f.Review(), "invalid_transition", "Only a pending declaration can be reviewed.");
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-06"), Trait("Classification", "A")]
    public async Task Multiple_unassigned_phone_matches_are_reported_after_the_status_is_staged()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); f.Store.Accounts.Clear(); f.Store.Accounts.Add(RetailerFixture.Account(AccountId, "a@example.test")); f.Store.Accounts.Add(RetailerFixture.Account(Guid.Parse("b1000000-0000-0000-0000-000000000011"), "b@example.test"));
        await f.Error(() => f.Review(), "conflict", "Có nhiều tài khoản Retailer chưa liên kết trùng email hoặc số điện thoại của hồ sơ này (a@example.test / 0901234567, b@example.test / 0901234567). Vui lòng xóa hoặc sửa tài khoản trùng trước khi duyệt."); Assert.Equal(RetailerStatuses.Active, f.Row.Status); Assert.Null(f.Row.UserAccountId); Assert.NotNull(f.Store.Contact); Assert.Equal("KB-0001", f.Row.Code);
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-07"), Trait("Classification", "B")]
    public async Task Zero_approved_credit_limit_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); f.Row.UserAccountId = AccountId; f.Reviewed(await f.Review(limit: 0), limit: 0);
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-08"), Trait("Classification", "B")]
    public async Task Credit_limit_one_cent_below_zero_is_rejected_before_status_change()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); await f.Error(() => f.Review(limit: -.01m), "validation_error", "Admin must set a non-negative credit limit when approving."); Assert.Equal(RetailerStatuses.PendingApproval, f.Row.Status);
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-09"), Trait("Classification", "B")]
    public async Task Review_reason_at_2000_characters_is_accepted()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); var reason = new string('r', 2000); f.Reviewed(await f.Review(false, reason: reason), false, reason: reason);
    }

    [Fact, Trait("CaseId", "RETAILER-REVIEW-10"), Trait("Classification", "B")]
    public async Task Review_reason_at_2001_characters_is_rejected_before_status_change()
    {
        using var f = new RetailerFixture(RetailerStatuses.PendingApproval); await f.Error(() => f.Review(reason: new string('r', 2001)), "validation_error", "Review reason cannot exceed 2000 characters."); Assert.Equal(RetailerStatuses.PendingApproval, f.Row.Status);
    }

}
