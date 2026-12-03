using System.Globalization;
using System.Text;
using System.Text.Json;
using GameSidebar.Application.Recognition;

namespace GameSidebar.App.Storage;

public sealed record OperatorCatalog(IReadOnlyList<TaggedOperator> Operators,
    IReadOnlyList<string> ViceCovenants, IReadOnlyList<string> AllowedTags, string RecognitionSignature)
{
    public string? UpdatedAt { get; init; }
    public string FilePath { get; init; } = "";
    public bool IsDefault { get; init; }
}

public sealed class OperatorCatalogStore(string? directory = null, string? bundledDirectory = null)
{
    private const string ArchivePrefix = "干员详细数据";
    private const string LegacyCatalogName = "干员详细信息.json";
    private const string RulesName = "干员禁用规则.json";
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public string DirectoryPath { get; } = directory ?? Path.Combine(AppContext.BaseDirectory, "recognition", "data");
    public string FilePath => ResolveCatalogPath(SelectedFileName);
    public string? SelectedFileName => ReadSelection();
    public string PortraitDirectory => Path.Combine(bundledDirectory ?? DirectoryPath, "portraits");
    public string ImportDirectory => Path.Combine(DirectoryPath, "imports");
    public string BackupDirectory => Path.Combine(DirectoryPath, "backups");
    private string SelectionPath => Path.Combine(DirectoryPath, "selected-catalog.json");
    private string RulesPath => Path.Combine(DirectoryPath, RulesName);
    private string BundledDataDirectory => bundledDirectory ?? DirectoryPath;

    public void EnsureDataFiles()
    {
        if (bundledDirectory is null) return;
        Directory.CreateDirectory(DirectoryPath);
        CopyIfMissing(Path.Combine(bundledDirectory, RulesName), RulesPath);
    }

    public DirectoryInfo EnsureImportDirectory()
    {
        var folder = Directory.CreateDirectory(ImportDirectory);
        if ((folder.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("干员数据目录必须是实际文件夹。");
        foreach (var archive in BundledArchives())
            CopyIfMissing(archive, Path.Combine(folder.FullName, Path.GetFileName(archive)));
        var legacy = Path.Combine(DirectoryPath, LegacyCatalogName);
        if (File.Exists(legacy))
            CopyIfMissing(legacy, Path.Combine(folder.FullName, "旧版干员详细信息.json"));
        return folder;
    }

    public IReadOnlyList<string> ListImportFiles() => EnsureImportDirectory().EnumerateFiles()
        .Where(file => file.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
            (file.Attributes & FileAttributes.ReparsePoint) == 0)
        .Select(file => file.Name).Order(StringComparer.OrdinalIgnoreCase).ToArray();

    public OperatorCatalog SelectCatalog(string fileName) => ChangeSelection(fileName);

    public OperatorCatalog RestoreDefault() => ChangeSelection(null);

    private OperatorCatalog ChangeSelection(string? selected)
    {
        EnsureDataFiles();
        Directory.CreateDirectory(DirectoryPath);
        // Keep the previous selection and its backup in sync across app instances.
        using var updateLock = File.Open(Path.Combine(DirectoryPath, ".catalog-update.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var catalog = ReadCatalog(selected, validateForWorker: true);
        var previousPath = PreviousCatalogPath();
        var temporary = SelectionPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(selected));
            if (previousPath is not null && previousPath != catalog.FilePath && File.Exists(previousPath))
            {
                Directory.CreateDirectory(BackupDirectory);
                var time = DateTimeOffset.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                var backup = Path.Combine(BackupDirectory, $"干员详细数据-{time}-{Guid.NewGuid():N}.json");
                CopyIfMissing(previousPath, backup);
            }
            File.Move(temporary, SelectionPath, overwrite: true);
        }
        finally { File.Delete(temporary); }
        return catalog;
    }

    public OperatorCatalog Load()
    {
        EnsureDataFiles();
        return ReadCatalog(SelectedFileName);
    }

    private OperatorCatalog ReadCatalog(string? selected, bool validateForWorker = false)
    {
        var path = ResolveCatalogPath(selected);
        return ParseCatalog(ReadUtf8(path), ReadUtf8(RulesPath), validateForWorker) with
        {
            FilePath = path,
            IsDefault = selected is null
        };
    }

    private string? PreviousCatalogPath()
    {
        try { return FilePath; }
        catch (Exception e) when (e is InvalidDataException or FileNotFoundException) { return null; }
    }

    private string? ReadSelection()
    {
        try { return JsonSerializer.Deserialize<string>(File.ReadAllText(SelectionPath)); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        catch (JsonException e) { throw new InvalidDataException("无法读取上次选择的干员数据。", e); }
    }

    private string ResolveCatalogPath(string? selected)
    {
        if (selected is null)
            return BundledArchives().FirstOrDefault() ?? Path.Combine(BundledDataDirectory, LegacyCatalogName);
        if (selected != Path.GetFileName(selected) || selected.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
            !Path.GetExtension(selected).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("请选择数据目录中的 JSON 文件。");
        var folder = new DirectoryInfo(ImportDirectory);
        if (!folder.Exists || (folder.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException("找不到可用的干员数据目录。");
        var file = new FileInfo(Path.Combine(folder.FullName, selected));
        if (!file.Exists || (file.Attributes & FileAttributes.ReparsePoint) != 0)
            throw new InvalidDataException($"找不到可用的干员数据文件 {selected}。");
        return file.FullName;
    }

    private IEnumerable<string> BundledArchives()
    {
        if (!Directory.Exists(BundledDataDirectory)) return [];
        return Directory.EnumerateFiles(BundledDataDirectory, $"{ArchivePrefix}*.json")
            .Where(path =>
            {
                var name = Path.GetFileNameWithoutExtension(path);
                return Path.GetExtension(path) == ".json" &&
                    name.StartsWith(ArchivePrefix, StringComparison.Ordinal) &&
                    name.Length == ArchivePrefix.Length + 8 &&
                    DateOnly.TryParseExact("20" + name[ArchivePrefix.Length..], "yyyy-MM-dd",
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
            }).OrderDescending(StringComparer.Ordinal);
    }

    private static void CopyIfMissing(string source, string destination)
    {
        if (File.Exists(destination)) return;
        // Install a complete file atomically without overwriting an edit or a racing first run.
        var temporary = destination + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.Copy(source, temporary);
            try { File.Move(temporary, destination); }
            catch (IOException) when (File.Exists(destination)) { }
        }
        finally { File.Delete(temporary); }
    }

    private static string ReadUtf8(string path)
    {
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(path);
        if (bytes.StartsWith(Encoding.UTF8.Preamble))
            bytes = bytes[Encoding.UTF8.Preamble.Length..];
        try { return StrictUtf8.GetString(bytes); }
        catch (DecoderFallbackException e) { throw new InvalidDataException("请将 JSON 文件保存为 UTF-8。", e); }
    }

    private static OperatorCatalog ParseCatalog(string catalogJson, string rulesJson, bool validateForWorker = false)
    {
        try
        {
            using var rules = JsonDocument.Parse(rulesJson);
            var options = rules.RootElement.GetProperty("covenantOptions");
            var main = Names(options.GetProperty("mainCovenant"), "主盟约选项", validateForWorker);
            var vice = Names(options.GetProperty("viceCovenant"), "副盟约选项", validateForWorker);
            if (validateForWorker && (main.Length + vice.Length == 0 ||
                main.Concat(vice).Distinct(StringComparer.Ordinal).Count() != main.Length + vice.Length))
                throw new InvalidDataException("禁用规则中的盟约选项为空或有重复。");
            using var document = JsonDocument.Parse(catalogJson);
            var updatedAt = document.RootElement.TryGetProperty("updatedAt", out var date) &&
                date.ValueKind == JsonValueKind.String ? date.GetString()?.Trim() : null;
            // No whitelist means no visible tags. Never infer permissions from operator entries.
            var allowedTags = document.RootElement.TryGetProperty("allowedTags", out var allowed)
                ? Names(allowed, "allowedTags") : [];
            var allowedTagSet = allowedTags.ToHashSet(StringComparer.Ordinal);
            var operators = document.RootElement.GetProperty("operators").EnumerateArray().Select(item =>
            {
                var name = Required(item, "name");
                var portrait = Required(item, "portrait");
                if (portrait.IndexOfAny(['/', '\\']) >= 0 || portrait is "." or "..")
                    throw new InvalidDataException($"{name} 的 portrait 必须是头像文件名。");
                var op = new TaggedOperator(Required(item, "id"), name, portrait,
                    Names(item.GetProperty("mainCovenant"), $"{name}.mainCovenant", validateForWorker),
                    Names(item.GetProperty("viceCovenant"), $"{name}.viceCovenant", validateForWorker),
                    item.TryGetProperty("tag", out var tags)
                        ? Names(tags, $"{name}.tag").Where(allowedTagSet.Contains).ToArray() : []);
                if (op.MainCovenant.Except(main).Any() || op.ViceCovenant.Except(vice).Any())
                    throw new InvalidDataException($"{name} 的盟约不在盟约选项中。");
                if (item.TryGetProperty("tagCovenants", out var scopes))
                {
                    if (scopes.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException($"{name}.tagCovenants 必须是对象，例如 {{\"叠层核心\":[\"迅捷\"]}}。");
                    var mapping = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                    foreach (var entry in scopes.EnumerateObject())
                    {
                        var tag = entry.Name.Trim();
                        var covenants = Names(entry.Value, $"{name}.tagCovenants.{tag}");
                        if (covenants.Except(op.ViceCovenant).Any())
                            throw new InvalidDataException($"{name}.tagCovenants.{tag} 的盟约必须属于该干员的 viceCovenant。");
                        if (!mapping.TryAdd(tag, covenants))
                            throw new InvalidDataException($"{name}.tagCovenants 包含重复标签：{tag}。");
                    }
                    op = op with { TagCovenants = mapping };
                }
                if (item.TryGetProperty("rank", out var rank))
                {
                    if (rank.ValueKind != JsonValueKind.Number || !rank.TryGetInt32(out var value) || value is < 1 or > 6)
                        throw new InvalidDataException($"{name}.rank 必须是 1～6 的整数。");
                    op = op with { Rank = value };
                }
                return op;
            }).ToArray();
            if (operators.Length == 0 || operators.DistinctBy(o => o.Id).Count() != operators.Length ||
                operators.DistinctBy(o => o.Name).Count() != operators.Length)
                throw new InvalidDataException("干员库为空，或包含重复 ID / 名称。");
            // Tags, ranks and portraits can be reloaded without rerunning OCR; covenant/roster changes cannot.
            var signature = JsonSerializer.Serialize(new { main, vice, operators = operators.Select(o =>
                new { o.Id, o.Name, o.MainCovenant, o.ViceCovenant }) });
            return new(operators, vice, allowedTags, signature)
            {
                UpdatedAt = string.IsNullOrEmpty(updatedAt) ? null : updatedAt
            };
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            throw new InvalidDataException("干员 JSON 格式无效。请检查 operators、盟约数据和标签字段。", e);
        }
    }

    private static string Required(JsonElement item, string key) =>
        item.GetProperty(key).GetString() is { } text && !string.IsNullOrWhiteSpace(text)
            ? text : throw new InvalidDataException($"干员的 {key} 不能为空。");

    private static string[] Names(JsonElement array, string field, bool exact = false)
    {
        if (array.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException($"{field} 必须是字符串数组。");
        var names = array.EnumerateArray().Select(x => x.GetString()).ToArray();
        if (names.Any(string.IsNullOrWhiteSpace)) throw new InvalidDataException($"{field} 不能包含空标签。");
        if (exact)
        {
            if (names.Any(name => name != name!.Trim()))
                throw new InvalidDataException($"{field} 中的盟约名称不能包含首尾空白。");
            return names.Select(name => name!).ToArray();
        }
        return names.Select(x => x!.Trim()).Distinct(StringComparer.Ordinal).ToArray();
    }
}
