using System.Reflection;
using System.Text.Json;

namespace RiftBrief.Core.Engine.RolePrediction;

/// <summary>
/// Parses pickrate tables in Meraki Analytics <c>championrates.json</c> format:
/// <c>{ "patch": "16.24", "data": { "79": { "TOP": { "playRate": 3.4 }, ... } } }</c>.
/// </summary>
public sealed class MerakiChampionPickRateProvider : IChampionPickRateProvider
{
    public const string EmbeddedSeedResourceName = "RiftBrief.Core.meraki_championrates_seed.json";

    private readonly IReadOnlyDictionary<int, ChampionRoleRates> _ratesByChampion;

    public string? Patch { get; }

    public MerakiChampionPickRateProvider(
        IReadOnlyDictionary<int, ChampionRoleRates> ratesByChampion,
        string? patch = null)
    {
        ArgumentNullException.ThrowIfNull(ratesByChampion);
        _ratesByChampion = ratesByChampion;
        Patch = string.IsNullOrWhiteSpace(patch) ? null : patch.Trim();
    }

    public ChampionRoleRates? TryGetRates(int championId)
        => championId > 0 && _ratesByChampion.TryGetValue(championId, out var rates) ? rates : null;

    public static MerakiChampionPickRateProvider CreateEmbeddedDefault()
    {
        var assembly = typeof(MerakiChampionPickRateProvider).GetTypeInfo().Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedSeedResourceName)
            ?? throw new InvalidOperationException($"Embedded resource '{EmbeddedSeedResourceName}' not found.");
        using var reader = new StreamReader(stream);
        return FromJson(reader.ReadToEnd());
    }

    public static MerakiChampionPickRateProvider FromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return FromJson(File.ReadAllText(filePath));
    }

    public static MerakiChampionPickRateProvider FromJson(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Meraki championrates JSON root must be an object.");
        }

        string? patch = null;
        if (root.TryGetProperty("patch", out var patchProp) && patchProp.ValueKind == JsonValueKind.String)
        {
            patch = patchProp.GetString();
        }

        if (!root.TryGetProperty("data", out var dataElement) || dataElement.ValueKind != JsonValueKind.Object)
        {
            throw new FormatException("Meraki championrates JSON must contain a 'data' object.");
        }

        var map = new Dictionary<int, ChampionRoleRates>();
        foreach (var champProp in dataElement.EnumerateObject())
        {
            if (!int.TryParse(champProp.Name, out var championId) ||
                championId <= 0 ||
                champProp.Value.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            double top = 0, jungle = 0, mid = 0, adc = 0, support = 0;

            foreach (var roleProp in champProp.Value.EnumerateObject())
            {
                if (!DraftRoleExtensions.TryParse(roleProp.Name, out var role))
                {
                    continue;
                }

                var rate = ReadPlayRate(roleProp.Value);
                switch (role)
                {
                    case DraftRole.Top:
                        top = rate;
                        break;
                    case DraftRole.Jungle:
                        jungle = rate;
                        break;
                    case DraftRole.Mid:
                        mid = rate;
                        break;
                    case DraftRole.Adc:
                        adc = rate;
                        break;
                    case DraftRole.Support:
                        support = rate;
                        break;
                }
            }

            map[championId] = new ChampionRoleRates(championId, top, jungle, mid, adc, support);
        }

        return new MerakiChampionPickRateProvider(map, patch);
    }

    private static double ReadPlayRate(JsonElement roleValue)
    {
        if (roleValue.ValueKind == JsonValueKind.Number && roleValue.TryGetDouble(out var direct))
        {
            return SanitizeRate(direct);
        }

        if (roleValue.ValueKind != JsonValueKind.Object)
        {
            return 0.0;
        }

        foreach (var prop in roleValue.EnumerateObject())
        {
            if (string.Equals(prop.Name, "playRate", StringComparison.OrdinalIgnoreCase) &&
                prop.Value.ValueKind == JsonValueKind.Number &&
                prop.Value.TryGetDouble(out var playRate))
            {
                return SanitizeRate(playRate);
            }
        }

        return 0.0;
    }

    private static double SanitizeRate(double value)
        => double.IsFinite(value) && value > 0.0 ? value : 0.0;
}
