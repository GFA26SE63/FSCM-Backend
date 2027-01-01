using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.WarehouseConfiguration;

internal static class ReceivingReaderFixture
{
    internal static readonly string[] Keys =
    [
        "receiving.quarantine_reasons", "receiving.quarantine_locations",
        "receiving.discrepancy_reasons", "receiving.return_discrepancy_reasons"
    ];

    internal static ReceivingReasonLists Defaults(bool returns = false) => new(
        Rows("Thùng rách hoặc móp", "Hàng hư hỏng", "Nghi ngờ chất lượng"), Rows("Khu cách ly"),
        returns ? Rows("Nhà bán lẻ chưa bàn giao đủ", "Thiếu trong quá trình thu hồi/vận chuyển")
            : Rows("Nhà máy giao thiếu", "Nhà máy giao dư", "Thùng hỏng cách ly"),
        Rows("Nhà bán lẻ chưa bàn giao đủ", "Thiếu trong quá trình thu hồi/vận chuyển"));

    internal static void Configure(ConfigurationReadStore store)
    {
        store.Values[Keys[0]] = """[" Khác ",{"label":"Old","enabled":false}]""";
        store.Values[Keys[1]] = """[{"label":" Zone ","enabled":true},{"label":"OldZone","enabled":false}]""";
        store.Values[Keys[2]] = """["Factory",{"label":"OldFactory","enabled":false}]""";
        store.Values[Keys[3]] = """["Retailer",{"label":"OldRetailer","enabled":false}]""";
    }

    internal static ReceivingReasonLists Configured(string mode) => mode == "settings"
        ? new([new("Khác", true), new("Old", false)], [new("Zone", true), new("OldZone", false)],
            [new("Factory", true), new("OldFactory", false)], [new("Retailer", true), new("OldRetailer", false)])
        : new(Rows("Khác"), Rows("Zone"), mode == "return" ? Rows("Retailer") : Rows("Factory"), Rows("Retailer"));

    internal static ReasonSetting[] Rows(params string[] labels) => labels.Select(label => new ReasonSetting(label, true)).ToArray();

    internal static void Equal(ReceivingReasonLists expected, ReceivingReasonLists actual)
    {
        Assert.Equal(expected.QuarantineReasons, actual.QuarantineReasons);
        Assert.Equal(expected.QuarantineLocations, actual.QuarantineLocations);
        Assert.Equal(expected.DiscrepancyReasons, actual.DiscrepancyReasons);
        Assert.Equal(expected.ReturnDiscrepancyReasons, actual.ReturnDiscrepancyReasons);
    }
}
