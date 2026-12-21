using System.Text;
using System.Text.RegularExpressions;

namespace RiftBrief.Core.Knowledge;

/// <summary>
/// Strictly read-only loader for local /knowledge/ markdown documents.
/// Loads lazily once (0 ms on subsequent reads) and degrades cleanly when files are absent.
/// </summary>
public sealed partial class LocalKnowledgeProvider : IKnowledgeProvider
{
    public const string PlaybookFileName = "s16_jungle_playbook.md";
    public const string OtpProfileFileName = "otp_champ_profile.md";
    private const int MaxParentWalkLevels = 6;

    private readonly string? _explicitKnowledgeDirectory;
    private readonly Lazy<KnowledgeSnapshot> _snapshot;

    public LocalKnowledgeProvider(string? knowledgeDirectory = null)
    {
        _explicitKnowledgeDirectory = string.IsNullOrWhiteSpace(knowledgeDirectory)
            ? null
            : knowledgeDirectory.Trim();
        _snapshot = new Lazy<KnowledgeSnapshot>(LoadSnapshot, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public KnowledgeSnapshot GetSnapshot() => _snapshot.Value;

    public string? TryGetOtpChampionSection(string? championName)
    {
        if (string.IsNullOrWhiteSpace(championName))
        {
            return null;
        }

        var snapshot = _snapshot.Value;
        if (!snapshot.IsLoaded || snapshot.OtpChampionSections.Count == 0)
        {
            return null;
        }

        var trimmed = championName.Trim();
        if (snapshot.OtpChampionSections.TryGetValue(trimmed, out var exact))
        {
            return exact;
        }

        var normalizedQuery = NormalizeChampionKey(trimmed);
        foreach (var (key, section) in snapshot.OtpChampionSections)
        {
            if (string.Equals(NormalizeChampionKey(key), normalizedQuery, StringComparison.Ordinal))
            {
                return section;
            }
        }

        return null;
    }

    private KnowledgeSnapshot LoadSnapshot()
    {
        var directory = ResolveKnowledgeDirectory();
        if (directory is null)
        {
            return CreateEmptySnapshot();
        }

        var playbookPath = Path.Combine(directory, PlaybookFileName);
        var otpPath = Path.Combine(directory, OtpProfileFileName);

        var playbook = ReadAllTextReadOnly(playbookPath);
        var otpProfile = ReadAllTextReadOnly(otpPath);

        if (string.IsNullOrWhiteSpace(playbook) && string.IsNullOrWhiteSpace(otpProfile))
        {
            return CreateEmptySnapshot();
        }

        var sections = ParseOtpChampionSections(otpProfile);
        return new KnowledgeSnapshot(
            IsLoaded: true,
            PlaybookMarkdown: playbook,
            OtpProfileMarkdown: otpProfile,
            OtpChampionSections: sections);
    }

    private string? ResolveKnowledgeDirectory()
    {
        if (_explicitKnowledgeDirectory is not null)
        {
            return Directory.Exists(_explicitKnowledgeDirectory) ? _explicitKnowledgeDirectory : null;
        }

        var baseCandidate = Path.Combine(AppContext.BaseDirectory, "knowledge");
        if (Directory.Exists(baseCandidate))
        {
            return baseCandidate;
        }

        var current = new DirectoryInfo(AppContext.BaseDirectory).Parent;
        for (var level = 0; level < MaxParentWalkLevels && current is not null; level++)
        {
            var candidate = Path.Combine(current.FullName, "knowledge");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }

    private static string ReadAllTextReadOnly(string path)
    {
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            using var stream = new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            return reader.ReadToEnd();
        }
        catch (IOException)
        {
            return string.Empty;
        }
        catch (UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    internal static IReadOnlyDictionary<string, string> ParseOtpChampionSections(string markdown)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return result;
        }

        var normalized = markdown.Replace("\r\n", "\n").Replace('\r', '\n');
        var lines = normalized.Split('\n');

        string? currentChampion = null;
        int currentHeaderLevel = 0;
        var buffer = new List<string>();

        void Flush()
        {
            if (currentChampion is null)
            {
                return;
            }

            var content = string.Join('\n', buffer).Trim();
            if (!string.IsNullOrWhiteSpace(content))
            {
                result[currentChampion] = content;
            }

            currentChampion = null;
            currentHeaderLevel = 0;
            buffer.Clear();
        }

        foreach (var line in lines)
        {
            var primaryMatch = PrimaryOtpHeaderRegex().Match(line);
            if (primaryMatch.Success)
            {
                Flush();
                currentChampion = CleanChampionHeaderName(primaryMatch.Groups[1].Value);
                currentHeaderLevel = 2;
                buffer.Add(line);
                continue;
            }

            var backupMatch = BackupOtpHeaderRegex().Match(line);
            if (backupMatch.Success)
            {
                Flush();
                currentChampion = CleanChampionHeaderName(backupMatch.Groups[1].Value);
                currentHeaderLevel = 3;
                buffer.Add(line);
                continue;
            }

            if (currentChampion is not null)
            {
                var headingMatch = MarkdownHeadingRegex().Match(line);
                if (headingMatch.Success)
                {
                    var level = headingMatch.Groups[1].Value.Length;
                    if (level <= currentHeaderLevel)
                    {
                        Flush();
                        continue;
                    }
                }

                buffer.Add(line);
            }
        }

        Flush();
        return result;
    }

    private static string CleanChampionHeaderName(string raw)
    {
        var text = raw.Trim();
        var parenIdx = text.IndexOf('(');
        if (parenIdx > 0)
        {
            text = text[..parenIdx].Trim();
        }

        return text;
    }

    private static string NormalizeChampionKey(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
        {
            if (char.IsLetterOrDigit(ch))
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        return sb.ToString();
    }

    private static KnowledgeSnapshot CreateEmptySnapshot() =>
        new(
            IsLoaded: false,
            PlaybookMarkdown: string.Empty,
            OtpProfileMarkdown: string.Empty,
            OtpChampionSections: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));

    [GeneratedRegex(@"^##\s+PRIMARY\s+OTP:\s*(.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PrimaryOtpHeaderRegex();

    [GeneratedRegex(@"^###\s+\d+\.\s*(.+?)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupOtpHeaderRegex();

    [GeneratedRegex(@"^(#{1,6})\s+")]
    private static partial Regex MarkdownHeadingRegex();
}
