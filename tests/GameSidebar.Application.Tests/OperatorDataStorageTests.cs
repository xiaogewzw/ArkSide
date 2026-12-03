using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using GameSidebar.App.Storage;

namespace GameSidebar.Application.Tests;

public sealed class OperatorDataStorageTests : IDisposable
{
    private const string Older = "干员详细数据26-11-08.json";
    private const string Newest = "干员详细数据26-12-02.json";
    private const string Rules = "干员禁用规则.json";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ArkSide data tests", Guid.NewGuid().ToString("N"));
    private string Bundled => Path.Combine(_root, "signed app", "recognition", "data");
    private string UserData => Path.Combine(_root, "用户配置", "recognition", "data");

    public OperatorDataStorageTests()
    {
        Directory.CreateDirectory(Path.Combine(Bundled, "portraits"));
        WriteArchive(Older, "历史标签", "2026.11.08");
        WriteArchive(Newest, "默认标签", "2026.12.02");
        File.WriteAllText(Path.Combine(Bundled, Rules),
            """{"covenantOptions":{"mainCovenant":["主盟约"],"viceCovenant":["副盟约"]}}""");
        File.WriteAllText(Path.Combine(Bundled, "portraits", "头像.png"), "bundled portrait");
    }

    [Fact]
    public void Default_uses_the_latest_valid_archive_date_and_keeps_assets_in_the_bundle()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        File.SetLastWriteTimeUtc(Path.Combine(Bundled, Older), DateTime.UtcNow);
        File.SetLastWriteTimeUtc(Path.Combine(Bundled, Newest), DateTime.UtcNow.AddDays(-5));
        WriteArchive("干员详细数据26-99-99.json", "无效日期");
        File.WriteAllText(Path.Combine(Bundled, "干员详细信息.json"), "{ legacy");

        var active = store.Load();
        Assert.True(active.IsDefault);
        Assert.Equal(Path.Combine(Bundled, Newest), active.FilePath);
        Assert.Equal("2026.12.02", active.UpdatedAt);
        Assert.Equal(Path.Combine(Bundled, "portraits"), store.PortraitDirectory);
        Assert.False(Directory.Exists(Path.Combine(UserData, "portraits")));
        Assert.Equal(File.ReadAllText(Path.Combine(Bundled, Rules)), File.ReadAllText(Path.Combine(UserData, Rules)));
        Assert.Equal(new[] { Older, Newest }, store.ListImportFiles());
        foreach (var name in new[] { Older, Newest })
            Assert.Equal(File.ReadAllBytes(Path.Combine(Bundled, name)), File.ReadAllBytes(Path.Combine(store.ImportDirectory, name)));
    }

    [Fact]
    public void Pinned_file_is_read_directly_and_survives_restarts_and_newer_bundles()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.EnsureImportDirectory();
        Assert.Equal("2026.11.08", store.SelectCatalog(Older).UpdatedAt);
        var path = Path.Combine(store.ImportDirectory, Older);
        File.WriteAllText(path, File.ReadAllText(path).Replace("历史标签", "自定义标签"));
        File.AppendAllText(Path.Combine(UserData, Rules), "\n");
        const string future = "干员详细数据27-01-01.json";
        WriteArchive(future, "新版标签", "2027.01.01");

        var restarted = new OperatorCatalogStore(UserData, Bundled);
        Assert.Equal(Older, restarted.SelectedFileName);
        Assert.Equal(path, restarted.FilePath);
        Assert.False(restarted.Load().IsDefault);
        Assert.Equal(new[] { "自定义标签" }, restarted.Load().Operators.Single().Tag);
        Assert.Equal(new[] { "历史标签" }, ReadTagsFromBundle(Older));
        Assert.EndsWith("\n", File.ReadAllText(Path.Combine(UserData, Rules)));

        Assert.True(restarted.RestoreDefault().IsDefault);
        Assert.Equal(future, Path.GetFileName(restarted.FilePath));
        Assert.Null(new OperatorCatalogStore(UserData, Bundled).SelectedFileName);
    }

    [Fact]
    public void Missing_rules_are_reseeded_without_switching_the_selected_file()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.EnsureImportDirectory();
        store.SelectCatalog(Older);
        File.Delete(Path.Combine(UserData, Rules));
        Assert.Equal(new[] { "历史标签" }, new OperatorCatalogStore(UserData, Bundled).Load().AllowedTags);
        Assert.True(File.Exists(Path.Combine(UserData, Rules)));
    }

    [Fact]
    public void Invalid_active_file_reports_an_error_and_can_be_reset_without_overwriting_it()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.EnsureImportDirectory();
        var selected = store.SelectCatalog(Older).FilePath;
        File.WriteAllText(selected, "{ invalid");

        var restarted = new OperatorCatalogStore(UserData, Bundled);
        Assert.Throws<InvalidDataException>(() => restarted.Load());
        Assert.Equal(Older, restarted.SelectedFileName);
        Assert.True(restarted.RestoreDefault().IsDefault);
        Assert.Equal("{ invalid", File.ReadAllText(selected));
        Assert.Contains(Directory.GetFiles(store.BackupDirectory), path => File.ReadAllText(path) == "{ invalid");
    }

    [Fact]
    public void Selected_operator_covenants_are_validated_against_the_user_rules()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.Load();
        store.EnsureImportDirectory();
        foreach (var path in new[] { Path.Combine(store.ImportDirectory, Older), Path.Combine(UserData, Rules) })
            File.WriteAllText(path, File.ReadAllText(path).Replace("副盟约", "用户副盟约"));

        var catalog = store.SelectCatalog(Older);
        Assert.Equal(new[] { "用户副盟约" }, catalog.ViceCovenants);
        Assert.Equal(new[] { "用户副盟约" }, catalog.Operators.Single().ViceCovenant);
    }

    [Fact]
    public async Task Concurrent_first_run_initialization_writes_complete_files()
    {
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            var instance = new OperatorCatalogStore(UserData, Bundled);
            instance.EnsureDataFiles();
            instance.EnsureImportDirectory();
        })));
        var store = new OperatorCatalogStore(UserData, Bundled);
        Assert.Single(store.Load().Operators);
        Assert.Equal(new[] { Older, Newest }, store.ListImportFiles());
        Assert.Empty(Directory.GetFiles(UserData, "*.tmp", SearchOption.AllDirectories));
    }

    [Fact]
    public void Only_json_files_directly_in_the_designated_directory_can_be_selected()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        var folder = store.EnsureImportDirectory();
        var bundledJson = File.ReadAllText(Path.Combine(Bundled, Newest));
        var outside = Path.Combine(UserData, "外部.json");
        File.WriteAllText(outside, bundledJson);
        File.WriteAllText(Path.Combine(folder.CreateSubdirectory("nested").FullName, "版本.json"), bundledJson);
        File.WriteAllText(Path.Combine(folder.FullName, "备注.txt"), bundledJson);
        File.WriteAllText(Path.Combine(folder.FullName, "我的 版本.JSON"), bundledJson);
        if (!OperatingSystem.IsWindows())
            File.CreateSymbolicLink(Path.Combine(folder.FullName, "快捷.json"), outside);

        Assert.Equal(3, store.ListImportFiles().Count);
        Assert.Contains("我的 版本.JSON", store.ListImportFiles());
        foreach (var invalid in new[] { outside, "../外部.json", @"..\外部.json", "nested/版本.json", "备注.txt", "快捷.json" })
            Assert.Throws<InvalidDataException>(() => store.SelectCatalog(invalid));
    }

    [Fact]
    public void Selection_backs_up_the_previous_data_and_leaves_the_file_bytes_intact()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        var original = File.ReadAllBytes(store.Load().FilePath);
        var folder = store.EnsureImportDirectory();
        const string name = "干员详细数据99-01-01.JSON";
        var path = Path.Combine(folder.FullName, name);
        var contents = File.ReadAllText(Path.Combine(Bundled, Newest)).Replace("默认标签", "自定义标签");
        File.WriteAllText(path, contents, new UTF8Encoding(true));
        var imported = File.ReadAllBytes(path);

        Assert.Equal(Newest, Path.GetFileName(store.FilePath));
        Assert.Equal(path, store.SelectCatalog(name).FilePath);
        Assert.Equal(new[] { "自定义标签" }, store.Load().AllowedTags);
        Assert.Equal(original, File.ReadAllBytes(Assert.Single(Directory.GetFiles(store.BackupDirectory))));
        Assert.Equal(imported, File.ReadAllBytes(store.FilePath));
    }

    [Theory]
    [InlineData("{ broken")]
    [InlineData(null)]
    public void Invalid_selection_preserves_a_pinned_file_and_does_not_create_a_new_backup(string? malformed)
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        var folder = store.EnsureImportDirectory();
        var active = store.SelectCatalog(Older);
        var backup = Assert.Single(Directory.GetFiles(store.BackupDirectory));
        const string name = "候选.json";
        File.WriteAllText(Path.Combine(folder.FullName, name),
            malformed ?? File.ReadAllText(active.FilePath).Replace("副盟约", " 副盟约 "));

        Assert.Throws<InvalidDataException>(() => store.SelectCatalog(name));
        Assert.Equal(Older, new OperatorCatalogStore(UserData, Bundled).SelectedFileName);
        Assert.Equal(active.FilePath, store.Load().FilePath);
        Assert.Equal(backup, Assert.Single(Directory.GetFiles(store.BackupDirectory)));
    }

    [Fact]
    public void Selection_is_preserved_if_a_backup_cannot_be_written()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.Load();
        store.EnsureImportDirectory();
        File.WriteAllText(store.BackupDirectory, "同名文件");

        Assert.ThrowsAny<IOException>(() => store.SelectCatalog(Older));
        Assert.Null(store.SelectedFileName);
        Assert.Equal(Newest, Path.GetFileName(store.Load().FilePath));
        Assert.Empty(Directory.GetFiles(UserData, "*.tmp"));
    }

    [Fact]
    public void Deleted_selection_is_reported_until_the_user_restores_default()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        store.EnsureImportDirectory();
        File.WriteAllText(Path.Combine(store.ImportDirectory, "自定义.json"), File.ReadAllText(Path.Combine(Bundled, Older)));
        File.Delete(store.SelectCatalog("自定义.json").FilePath);

        var restarted = new OperatorCatalogStore(UserData, Bundled);
        Assert.Throws<InvalidDataException>(() => restarted.Load());
        Assert.Equal("自定义.json", restarted.SelectedFileName);
        Assert.Equal(Newest, Path.GetFileName(restarted.RestoreDefault().FilePath));
    }

    [Fact]
    public void Legacy_catalog_is_preserved_as_a_choice_while_default_uses_the_current_archive()
    {
        var store = new OperatorCatalogStore(UserData, Bundled);
        Directory.CreateDirectory(UserData);
        var legacy = Path.Combine(UserData, "干员详细信息.json");
        var custom = File.ReadAllText(Path.Combine(Bundled, Older))
            .Replace("\"updatedAt\":\"2026.11.08\",", "").Replace("历史标签", "旧用户标签");
        File.WriteAllText(legacy, custom);

        Assert.Equal("2026.12.02", store.Load().UpdatedAt);
        Assert.Contains("旧版干员详细信息.json", store.ListImportFiles());
        var selected = store.SelectCatalog("旧版干员详细信息.json");
        Assert.Null(selected.UpdatedAt);
        Assert.Equal(new[] { "旧用户标签" }, selected.AllowedTags);
        Assert.Equal(custom, File.ReadAllText(legacy));
    }

    private string[] ReadTagsFromBundle(string name)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(Bundled, name)));
        return json.RootElement.GetProperty("allowedTags").EnumerateArray().Select(value => value.GetString()!).ToArray();
    }

    private void WriteArchive(string name, string tag, string? updatedAt = null)
    {
        File.WriteAllText(Path.Combine(Bundled, name), JsonSerializer.Serialize(new
        {
            updatedAt, allowedTags = new[] { tag },
            operators = new[] { new { id = "1", name = "干员", portrait = "头像.png", tag = new[] { tag },
                mainCovenant = Array.Empty<string>(), viceCovenant = new[] { "副盟约" }, rank = 5 } }
        }, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
