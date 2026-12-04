using System.Globalization;
using System.Text.RegularExpressions;

namespace AutoTest.Application.Production;

/// <summary>
/// 生产 ECU 标签唯一格式：型号-客户-YYYYMMDD-五位流水号。
/// 全部按字符串处理，不生成编号、不剔除前导零。
/// </summary>
public sealed record EcuProductionBarcode(
    string FullBarcode, string ModelCode, string CustomerCode,
    string ProductionDate, string Sequence)
{
    private static readonly Regex ModelPattern = new(
        @"\A[A-Z0-9]{2,16}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex CustomerPattern = new(
        @"\A[A-Za-z0-9_]{1,32}\z",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DatePattern = new(
        @"\A[0-9]{8}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex SerialPattern = new(
        @"\A[0-9]{5}\z", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public string MatchKey => ModelCode + "-" + CustomerCode;

    public static bool TryParse(string? raw, out EcuProductionBarcode? barcode,
        out string reason)
    {
        barcode = null;
        reason = "";
        if (string.IsNullOrEmpty(raw) || raw != raw.Trim() ||
            raw.Any(char.IsControl))
        {
            reason = "ECU 编号不能为空、包含空格或控制字符。";
            return false;
        }
        var parts = raw.Split('-', StringSplitOptions.None);
        if (parts.Length != 4)
        {
            reason = "编号必须为 型号-客户-YYYYMMDD-五位流水号，共四段。";
            return false;
        }
        if (!ModelPattern.IsMatch(parts[0]))
        {
            reason = "产品型号必须为 2～16 位大写字母或数字。";
            return false;
        }
        if (!CustomerPattern.IsMatch(parts[1]))
        {
            reason = "客户代码必须为 1～32 位英文字母、数字或下划线。";
            return false;
        }
        if (!DatePattern.IsMatch(parts[2]) ||
            !DateOnly.TryParseExact(parts[2], "yyyyMMdd",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
        {
            reason = "生产日期必须为实际有效的 YYYYMMDD 日期。";
            return false;
        }
        if (!SerialPattern.IsMatch(parts[3]))
        {
            reason = "流水号必须为五位数字，前导零必须保留。";
            return false;
        }
        barcode = new EcuProductionBarcode(raw, parts[0], parts[1], parts[2], parts[3]);
        return true;
    }
}
