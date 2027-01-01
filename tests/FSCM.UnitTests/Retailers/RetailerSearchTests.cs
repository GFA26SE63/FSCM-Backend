using FSCM.Application.Features.EntityQueries;
using FSCM.Domain.Entities;

namespace FSCM.UnitTests.Retailers;

[Trait("ProductionMethod", "RetailerSearch.Apply(IQueryable<Retailer> retailers, IQueryable<UserAccount> accounts, string? search)")]
public sealed class RetailerSearchQueryTests
{
    private static readonly Guid First = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid Second = Guid.Parse("22222222-2222-2222-2222-222222222222");
    private static readonly Guid FirstUser = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid OtherUser = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");
    private static Retailer[] Rows() =>
    [
        new() { Id = First, Code = "RT-001", Name = "Cửa hàng An Phú", Address = "Quận Bình Thạnh", UserAccountId = FirstUser },
        new() { Id = Second, Code = "RT-002", Name = "Cửa hàng khác", Address = null, UserAccountId = null }
    ];
    private static IQueryable<UserAccount> Accounts() => new UserAccount[]
    {
        new() { Id = FirstUser, Phone = "0901234567" },
        new() { Id = OtherUser, Phone = "0987654321" },
        new() { Id = Guid.Parse("cccccccc-cccc-cccc-cccc-cccccccccccc"), Phone = null }
    }.AsQueryable();

    [Theory, Trait("Classification", "N")]
    [InlineData("RETAILER-SEARCH-01", " rt-001 ")]
    [InlineData("RETAILER-SEARCH-02", " AN PHÚ ")]
    [InlineData("RETAILER-SEARCH-03", " BÌNH THẠNH ")]
    [InlineData("RETAILER-SEARCH-04", "012345")]
    public void Code_name_address_and_linked_phone_are_searchable(string id, string term)
    {
        Assert.StartsWith("RETAILER-SEARCH-", id);
        var rows = Rows();
        var query = RetailerSearch.Apply(rows.AsQueryable(), Accounts(), term);
        Assert.Equal(new[] { First }, query.Select(r => r.Id));
        Assert.Equal(new[] { First, Second }, rows.Select(r => r.Id));
        Assert.Equal("Cửa hàng An Phú", rows[0].Name);
        Assert.Null(rows[1].Address);
    }

    [Fact, Trait("CaseId", "RETAILER-SEARCH-05"), Trait("Classification", "N")]
    public void A_phone_on_an_unlinked_account_does_not_match_any_retailer() =>
        Assert.Empty(RetailerSearch.Apply(Rows().AsQueryable(), Accounts(), "0987654321"));

    [Fact, Trait("CaseId", "RETAILER-SEARCH-06"), Trait("Classification", "A")]
    public void An_absent_retailer_query_is_outside_the_nonnullable_contract() =>
        Assert.Throws<ArgumentNullException>(() => RetailerSearch.Apply(null!, Accounts(), "RT"));

    [Fact, Trait("CaseId", "RETAILER-SEARCH-07"), Trait("Classification", "A")]
    public void An_absent_account_query_is_outside_the_nonnullable_contract() =>
        Assert.Throws<ArgumentNullException>(() => RetailerSearch.Apply(Rows().AsQueryable(), null!, "RT"));

    [Theory, Trait("Classification", "B")]
    [InlineData("RETAILER-SEARCH-08", null)]
    [InlineData("RETAILER-SEARCH-09", "")]
    [InlineData("RETAILER-SEARCH-10", " \t\r\n")]
    public void No_search_term_preserves_the_original_query_without_requiring_account_data(string id, string? term)
    {
        Assert.StartsWith("RETAILER-SEARCH-", id);
        var query = Rows().AsQueryable();
        Assert.Same(query, RetailerSearch.Apply(query, null!, term));
        Assert.Equal(new[] { First, Second }, query.Select(r => r.Id));
    }
}
