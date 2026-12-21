namespace RiftBrief.Core.Engine.RolePrediction;

public enum DraftRole
{
    Top = 0,
    Jungle = 1,
    Mid = 2,
    Adc = 3,
    Support = 4
}

public static class DraftRoleExtensions
{
    public static readonly IReadOnlyList<DraftRole> AllRoles =
    [
        DraftRole.Top,
        DraftRole.Jungle,
        DraftRole.Mid,
        DraftRole.Adc,
        DraftRole.Support
    ];

    public static string ToStandardRoleString(this DraftRole role) => role switch
    {
        DraftRole.Top => "TOP",
        DraftRole.Jungle => "JUNGLE",
        DraftRole.Mid => "MID",
        DraftRole.Adc => "BOT",
        DraftRole.Support => "SUPPORT",
        _ => "UNKNOWN"
    };

    public static string ToMerakiKey(this DraftRole role) => role switch
    {
        DraftRole.Top => "TOP",
        DraftRole.Jungle => "JUNGLE",
        DraftRole.Mid => "MIDDLE",
        DraftRole.Adc => "BOTTOM",
        DraftRole.Support => "UTILITY",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, "Unsupported draft role.")
    };

    public static bool TryParse(string? raw, out DraftRole role)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            role = default;
            return false;
        }

        switch (raw.Trim().ToUpperInvariant())
        {
            case "TOP":
                role = DraftRole.Top;
                return true;
            case "JUNGLE":
            case "JGL":
                role = DraftRole.Jungle;
                return true;
            case "MIDDLE":
            case "MID":
                role = DraftRole.Mid;
                return true;
            case "BOTTOM":
            case "BOT":
            case "ADC":
                role = DraftRole.Adc;
                return true;
            case "UTILITY":
            case "SUPPORT":
            case "SUP":
                role = DraftRole.Support;
                return true;
            default:
                role = default;
                return false;
        }
    }
}
