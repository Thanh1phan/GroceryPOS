namespace GroceryPOS.Application.Payments;

/// <summary>A bank that receives VietQR transfers, identified by its 6-digit BIN.</summary>
public sealed record VietQrBank(string Bin, string Name)
{
    public override string ToString() => Name;
}

/// <summary>
/// Banks the store's account can be at. BINs are those published by the State Bank of Vietnam (list of 31/12/2023,
/// công văn 1589/NHNN-TT); names are the current ones. Only add a bank after checking its BIN against an official
/// source: a wrong one sends the customer's money to another bank.
/// </summary>
public static class VietQrBanks
{
    public static IReadOnlyList<VietQrBank> All { get; } = new VietQrBank[]
    {
        new("970425", "ABBANK"),
        new("970416", "ACB"),
        new("970405", "Agribank"),
        new("970409", "Bac A Bank"),
        new("970438", "BAOVIET Bank"),
        new("970418", "BIDV"),
        new("970454", "BVBank (Bản Việt)"),
        new("970431", "Eximbank"),
        new("970408", "GPBank"),
        new("970437", "HDBank"),
        new("970434", "Indovina Bank"),
        new("970452", "KienlongBank"),
        new("970449", "LPBank"),
        new("970422", "MB Bank"),
        new("970414", "MBV (OceanBank)"),
        new("970426", "MSB"),
        new("970428", "Nam A Bank"),
        new("970419", "NCB"),
        new("970448", "OCB"),
        new("970430", "PGBank"),
        new("970439", "Public Bank Vietnam"),
        new("970412", "PVcomBank"),
        new("970403", "Sacombank"),
        new("970400", "Saigonbank"),
        new("970429", "SCB"),
        new("970440", "SeABank"),
        new("970443", "SHB"),
        new("970424", "Shinhan Bank"),
        new("970407", "Techcombank"),
        new("970423", "TPBank"),
        new("970458", "UOB Vietnam"),
        new("970441", "VIB"),
        new("970427", "VietABank"),
        new("970433", "VietBank"),
        new("970436", "Vietcombank"),
        new("970415", "VietinBank"),
        new("970432", "VPBank"),
        new("970421", "VRB"),
        new("970457", "Woori Bank"),
    };

    public static VietQrBank? Find(string? bin) =>
        string.IsNullOrWhiteSpace(bin) ? null : All.FirstOrDefault(b => b.Bin == bin.Trim());
}
