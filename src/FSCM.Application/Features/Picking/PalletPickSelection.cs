namespace FSCM.Application.Features.Picking;

public static class PalletPickSelection
{
    public static string[] Select(IReadOnlyCollection<string> contents, string mode, int quantity,
        IReadOnlyCollection<string>? excludedCartonCodes)
    {
        var excluded = (excludedCartonCodes ?? []).Select(c => c?.Trim() ?? "").ToArray();
        var all = contents.ToHashSet(StringComparer.Ordinal);
        if (all.Count == 0 || all.Count != contents.Count || all.Count > 1000 || quantity <= 0 ||
            excluded.Any(string.IsNullOrWhiteSpace) || excluded.Distinct(StringComparer.Ordinal).Count() != excluded.Length ||
            excluded.Any(c => !all.Contains(c)))
            throw PickingOperationException.Validation("Danh sách carton để lại phải khác nhau và thuộc pallet đã quét.");
        if (mode == "Full")
        {
            if (excluded.Length != 0 || quantity != contents.Count)
                throw PickingOperationException.Validation("Lấy nguyên pallet phải lấy toàn bộ carton, không có phần để lại.");
            return contents.ToArray();
        }
        if (mode != "Negative" || excluded.Length == 0 || quantity != contents.Count - excluded.Length)
            throw PickingOperationException.Validation("Quét đủ phần để lại: số lấy phải bằng số trên pallet trừ số để lại.");
        var retained = excluded.ToHashSet(StringComparer.Ordinal);
        return contents.Where(c => !retained.Contains(c)).ToArray();
    }
}
