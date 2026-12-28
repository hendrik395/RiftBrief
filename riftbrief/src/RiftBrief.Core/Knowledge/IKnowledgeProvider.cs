namespace RiftBrief.Core.Knowledge;

/// <summary>
/// Immutable, read-only Layer-3 coaching knowledge loaded from local /knowledge/ markdown files.
/// </summary>
public sealed record KnowledgeSnapshot(
    bool IsLoaded,
    string PlaybookMarkdown,
    string OtpProfileMarkdown,
    IReadOnlyDictionary<string, string> OtpChampionSections,
    string? SourceDirectory = null);

/// <summary>
/// Strictly read-only provider for local S16 coaching playbooks and OTP champion profiles.
/// Never writes files and never calls external networks.
/// </summary>
public interface IKnowledgeProvider
{
    KnowledgeSnapshot GetSnapshot();
    string? TryGetOtpChampionSection(string? championName);
}
