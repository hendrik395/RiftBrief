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
    public const string KnowledgeDirEnvVar = "AI_KNOWLEDGE_DIR";
    public const string ProjectFolderName = "LoL_Jungle";
    private const int MaxParentWalkLevels = 6;

    private readonly string? _explicitKnowledgeDirectory;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly string? _localAppDataDirectory;
    private readonly string _baseDirectory;
    private readonly object _snapshotLock = new();
    private Lazy<KnowledgeSnapshot> _snapshot;

    public LocalKnowledgeProvider(
        string? knowledgeDirectory = null,
        Func<string, string?>? getEnvironmentVariable = null,
        string? localAppDataDirectory = null,
        string? baseDirectory = null)
    {
        _explicitKnowledgeDirectory = string.IsNullOrWhiteSpace(knowledgeDirectory)
            ? null
            : knowledgeDirectory.Trim();
        _getEnvironmentVariable = getEnvironmentVariable ?? Environment.GetEnvironmentVariable;
        _localAppDataDirectory = localAppDataDirectory;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory.Trim();
        _snapshot = CreateLazySnapshot();
    }

    public KnowledgeSnapshot GetSnapshot()
    {
        Lazy<KnowledgeSnapshot> current;
        lock (_snapshotLock)
        {
            current = _snapshot;
        }

        return current.Value;
    }

    /// <summary>
    /// Invalidates the cached snapshot so the next read reloads local markdown files from disk.
    /// Does not perform any I/O or network calls.
    /// </summary>
    public void InvalidateCache()
    {
        lock (_snapshotLock)
        {
            _snapshot = CreateLazySnapshot();
        }
    }

    private Lazy<KnowledgeSnapshot> CreateLazySnapshot() =>
        new(LoadSnapshot, LazyThreadSafetyMode.ExecutionAndPublication);

    public string? TryGetOtpChampionSection(string? championName)
    {
        if (string.IsNullOrWhiteSpace(championName))
        {
            return null;
        }

        var snapshot = GetSnapshot();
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
            OtpChampionSections: sections,
            SourceDirectory: directory);
    }

    internal string? ResolveKnowledgeDirectory()
    {
        if (_explicitKnowledgeDirectory is not null)
        {
            return SafeDirectoryExists(_explicitKnowledgeDirectory) ? _explicitKnowledgeDirectory : null;
        }

        // 1. Primary: %AI_KNOWLEDGE_DIR%\LoL_Jungle (if env var set), else %LOCALAPPDATA%\AI_Knowledge\LoL_Jungle
        var primaryCandidate = ResolvePrimaryKnowledgeDirectory();
        if (primaryCandidate is not null && HasKnowledgeFiles(primaryCandidate))
        {
            return primaryCandidate;
        }

        // 2. Fallback: local repo ./knowledge/ folder (base dir, then parent walk)
        var baseCandidate = Path.Combine(_baseDirectory, "knowledge");
        if (HasKnowledgeFiles(baseCandidate))
        {
            return baseCandidate;
        }

        var current = SafeGetParent(_baseDirectory);
        for (var level = 0; level < MaxParentWalkLevels && current is not null; level++)
        {
            var candidate = Path.Combine(current.FullName, "knowledge");
            if (HasKnowledgeFiles(candidate))
            {
                return candidate;
            }

            current = current.Parent;
        }

        return null;
    }

    private string? ResolvePrimaryKnowledgeDirectory()
    {
        var envRoot = _getEnvironmentVariable(KnowledgeDirEnvVar);
        if (!string.IsNullOrWhiteSpace(envRoot))
        {
            return Path.Combine(envRoot.Trim(), ProjectFolderName);
        }

        var localAppData = _localAppDataDirectory
            ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrWhiteSpace(localAppData))
        {
            return Path.Combine(localAppData.Trim(), "AI_Knowledge", ProjectFolderName);
        }

        return null;
    }

    private static bool HasKnowledgeFiles(string directory)
    {
        if (!SafeDirectoryExists(directory))
        {
            return false;
        }

        return SafeFileExists(Path.Combine(directory, PlaybookFileName)) ||
               SafeFileExists(Path.Combine(directory, OtpProfileFileName));
    }

    private static bool SafeDirectoryExists(string path)
    {
        try
        {
            return Directory.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static bool SafeFileExists(string path)
    {
        try
        {
            return File.Exists(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static DirectoryInfo? SafeGetParent(string path)
    {
        try
        {
            return new DirectoryInfo(path).Parent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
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
        var text = raw.Trim().Trim('*').Trim();
        var parenIdx = text.IndexOf('(');
        if (parenIdx > 0)
        {
            text = text[..parenIdx].Trim();
        }

        return text.Trim('*').Trim();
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

    [GeneratedRegex(@"^##\s+\*{0,2}PRIMARY\s+OTP:\s*(.+?)\*{0,2}\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PrimaryOtpHeaderRegex();

    [GeneratedRegex(@"^###\s+\*{0,2}\d+\\?\.\s*(.+?)\*{0,2}\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex BackupOtpHeaderRegex();

    [GeneratedRegex(@"^(#{1,6})\s+")]
    private static partial Regex MarkdownHeadingRegex();
}
