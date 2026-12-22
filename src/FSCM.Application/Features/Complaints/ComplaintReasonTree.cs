namespace FSCM.Application.Features.Complaints;

public sealed record ComplaintHandlingOption(string Code, string Name);
public sealed record ComplaintReason(string Code, string Name, string RequestType, string IssueType,
    bool IsActive, ComplaintHandlingOption[] Options);

public sealed record ComplaintReasonTree(int Version, ComplaintReason[] Reasons)
{
    // Version zero keeps existing installations usable before the first configuration is saved.
    public static ComplaintReasonTree Defaults()
    {
        static ComplaintHandlingOption[] Options(string replacement) =>
        [
            new("Replacement", replacement),
            new("DebtOffset", "Cấn trừ công nợ"),
            new("CashRefund", "Hoàn tiền")
        ];
        return new(0, [
            new("Shortage", "Thiếu hàng", "Complaint", "Shortage", true, Options("Giao bù hàng")),
            new("Damaged", "Hàng hỏng / không sử dụng được", "Complaint", "Damaged", true, Options("Đổi hàng")),
            new("Return", "Trả hàng đã nhận", "Return", "Return", true, Options("Đổi hàng")),
            new("DamagedCollection", "Hàng hỏng cần thu hồi", "DamagedCollection", "Damaged", true, Options("Đổi hàng"))
        ]);
    }

    public ComplaintReasonTree Active() => this with { Reasons = Reasons.Where(r => r.IsActive).ToArray() };

    public ComplaintReasonTree Normalize()
    {
        if (Reasons is not { Length: > 0 } || Reasons.Any(r => r is null))
            throw ComplaintOperationException.Validation("Cần ít nhất một lý do hợp lệ.");
        var codes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var reasons = new List<ComplaintReason>();
        foreach (var reason in Reasons)
        {
            if (reason.Code is not { Length: > 0 and <= 64 } ||
                reason.Code.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_') || !codes.Add(reason.Code))
                throw ComplaintOperationException.Validation("Mã lý do không hợp lệ hoặc bị trùng.");
            var name = reason.Name?.Trim();
            if (name is not { Length: > 0 and <= 150 } || !names.Add($"{reason.RequestType}:{name}"))
                throw ComplaintOperationException.Validation("Tên lý do phải có 1–150 ký tự và không trùng trong cùng loại yêu cầu.");
            if ((reason.RequestType, reason.IssueType) is not
                (("Complaint", "Shortage" or "Damaged") or ("Return", "Return") or ("DamagedCollection", "Damaged")))
                throw ComplaintOperationException.Validation("Nhóm lý do không phù hợp với loại yêu cầu.");
            if (reason.Options is not { Length: > 0 and <= 3 } ||
                reason.Options.Any(o => o is null || o.Code is not ("Replacement" or "CashRefund" or "DebtOffset")
                    || o.Name?.Trim() is not { Length: > 0 and <= 150 }))
                throw ComplaintOperationException.Validation("Mỗi lý do cần có hình thức xử lý hợp lệ với tên từ 1–150 ký tự.");
            var options = reason.Options.Select(o => o with { Name = o.Name.Trim() }).ToArray();
            if (options.DistinctBy(o => o.Code).Count() != options.Length ||
                options.DistinctBy(o => o.Name, StringComparer.OrdinalIgnoreCase).Count() != options.Length)
                throw ComplaintOperationException.Validation("Mã và tên hình thức xử lý không được trùng trong cùng lý do.");
            reasons.Add(reason with { Name = name, Options = options });
        }
        return this with { Reasons = reasons.ToArray() };
    }

    // Called after checking the order's actual payment method. A preference never approves a resolution.
    public (ComplaintReason Reason, ComplaintHandlingOption Handling) Select(CreateComplaintData data)
    {
        var legacy = data.ReasonCode is null && data.RequestedHandling is null && data.ReasonVersion is null;
        if (!legacy && data.ReasonVersion is null)
            throw ComplaintOperationException.Validation("Thiếu phiên bản cấu hình lý do.");
        if (!legacy && data.ReasonVersion != Version) throw ComplaintOperationException.ReasonsChanged();

        // Older clients only sent the business issue and financial method. They can use their
        // original branch only while that exact reason and option are still enabled.
        var issue = data.RequestType switch
        {
            "Return" => "Return",
            "DamagedCollection" => "Damaged",
            _ => legacy && string.IsNullOrWhiteSpace(data.IssueType) ? "Shortage" : data.IssueType?.Trim()
        };
        var code = legacy ? (data.RequestType == "Complaint" ? issue : data.RequestType) : data.ReasonCode;
        var reason = Reasons.FirstOrDefault(r => r.IsActive && r.Code == code &&
            r.RequestType == data.RequestType && r.IssueType == issue);
        if (reason is null || !legacy && data.IssueType != reason.IssueType)
            throw ComplaintOperationException.Validation("Vui lòng chọn lý do phù hợp với loại yêu cầu.");
        var preference = legacy ? data.SettlementMethod : data.RequestedHandling;
        var option = reason.Options.FirstOrDefault(o => o.Code == preference);
        if (option is null || option.Code != "Replacement" && option.Code != data.SettlementMethod)
            throw ComplaintOperationException.Validation("Hình thức xử lý không phù hợp với lý do hoặc thanh toán của đơn.");
        return (reason, option);
    }
}
