namespace RiftBrief.Core.Engine.RolePrediction;

public sealed record ChampionRoleRates(
    int ChampionId,
    double Top,
    double Jungle,
    double Mid,
    double Adc,
    double Support)
{
    public double TotalRate =>
        Sanitize(Top) + Sanitize(Jungle) + Sanitize(Mid) + Sanitize(Adc) + Sanitize(Support);

    public double GetRate(DraftRole role) => role switch
    {
        DraftRole.Top => Sanitize(Top),
        DraftRole.Jungle => Sanitize(Jungle),
        DraftRole.Mid => Sanitize(Mid),
        DraftRole.Adc => Sanitize(Adc),
        DraftRole.Support => Sanitize(Support),
        _ => 0.0
    };

    private static double Sanitize(double value)
        => double.IsFinite(value) && value > 0.0 ? value : 0.0;
}

public interface IChampionPickRateProvider
{
    string? Patch { get; }
    ChampionRoleRates? TryGetRates(int championId);
}
