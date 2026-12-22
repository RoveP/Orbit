using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using Avalonia.Headless.XUnit;
using Orbit.Desktop.Services.Archives;

namespace Orbit.Desktop.Tests;

/// <summary>Browsing, extracting and compressing archives, and values travelling inside them.</summary>
public sealed class ArchivesTests : IDisposable
{
    private readonly World _w = new();
    private readonly ArchiveService _archives;
    private static CancellationToken None => CancellationToken.None;

    public ArchivesTests() => _archives = new ArchiveService(_w.Services);

    public void Dispose() => _w.Dispose();

    /// <summary>Work/ with files (a space and a non-ASCII letter in names) and a folder with a subfolder and an empty folder.</summary>
    private string[] Setup()
    {
        _w.File("Work/a b.txt", "hello");
        _w.File("Work/café.txt", "crème");
        _w.File("Work/Docs/brief.txt", "the brief");
        _w.File("Work/Docs/Deep/x.txt", "deep");
        _w.Folder("Work/Docs/Empty");
        return [_w.P("Work/a b.txt"), _w.P("Work/café.txt"), _w.P("Work/Docs")];
    }

    private static string[] Paths(IEnumerable<ArchiveEntry> entries) => entries.Select(e => e.Path).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Moves an archive away from what it was made of, as if it came from somewhere else.</summary>
    private string MoveTo(string archive, string folder)
    {
        var dest = Path.Combine(_w.Folder(folder), Path.GetFileName(archive));
        File.Move(archive, dest);
        return dest;
    }

    [AvaloniaTheory]
    [InlineData(ArchiveFormat.Zip, ".zip")]
    [InlineData(ArchiveFormat.SevenZip, ".7z")]
    public async Task Compresses_files_and_a_folder_and_lists_them(ArchiveFormat format, string ext)
    {
        var items = Setup();
        File.SetLastWriteTime(_w.P("Work/Docs/brief.txt"), new DateTime(2021, 3, 4, 10, 30, 0));
        var archive = await _archives.CompressAsync(items, format, None);

        Assert.Equal(_w.P("Work/Work" + ext), archive); // several items: named after their folder
        var all = await ArchiveService.ListAsync(archive, None);
        Assert.Equal(["Docs", "Docs/Deep", "Docs/Deep/x.txt", "Docs/Empty", "Docs/brief.txt", "a b.txt", "café.txt"], Paths(all));
        var brief = all.Single(e => e.Path == "Docs/brief.txt");
        Assert.Equal(("brief.txt", false, 9L), (brief.Name, brief.IsFolder, brief.Size));
        Assert.True(all.Single(e => e.Path == "Docs/Deep").IsFolder);
        Assert.Equal(new DateTime(2021, 3, 4), brief.Modified.Date); // tar lists older dates without the time
        Assert.InRange(all.Single(e => e.Path == "a b.txt").Modified, DateTime.Now.AddDays(-1), DateTime.Now.AddDays(1));

        Assert.Equal(["Docs", "a b.txt", "café.txt"], Paths(ArchiveService.Children(all, "")));
        Assert.Equal(["Docs/Deep", "Docs/Empty", "Docs/brief.txt"], Paths(ArchiveService.Children(all, "Docs")));
        Assert.Equal(["Docs/Deep/x.txt"], Paths(ArchiveService.Children(all, "Docs/Deep")));
    }

    [AvaloniaFact]
    public async Task Reads_and_extracts_a_tar_gz()
    {
        _w.File("Src/notes/todo.txt", "todo");
        var archive = _w.P("In/notes.tar.gz");
        await using (var gz = new GZipStream(File.Create(archive), CompressionLevel.Fastest))
            await TarFile.CreateFromDirectoryAsync(_w.P("Src"), gz, includeBaseDirectory: false);

        Assert.True(ArchiveService.IsArchive(archive));
        Assert.Equal(["notes", "notes/todo.txt"], Paths(await ArchiveService.ListAsync(archive, None)));
        Assert.Equal(_w.P("In/notes"), await _archives.ExtractHereAsync(archive, None));
        Assert.Equal("todo", File.ReadAllText(_w.P("In/notes/todo.txt")));
    }

    [AvaloniaFact]
    public async Task Archive_is_named_after_a_single_item_and_never_replaces_one()
    {
        var file = _w.File("Out/report.final.txt");
        Assert.Equal(_w.P("Out/report.final.zip"), await _archives.CompressAsync([file], ArchiveFormat.Zip, None));
        Assert.Equal(_w.P("Out/report.final (2).zip"), await _archives.CompressAsync([file], ArchiveFormat.Zip, None));
        var folder = _w.Folder("Out/v1.2");
        Assert.Equal(_w.P("Out/v1.2.7z"), await _archives.CompressAsync([folder], ArchiveFormat.SevenZip, None));
    }

    [AvaloniaTheory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.SevenZip)]
    public async Task Extract_here_puts_a_single_top_level_item_straight_in(ArchiveFormat format)
    {
        Setup();
        var archive = MoveTo(await _archives.CompressAsync([_w.P("Work/Docs")], format, None), "Out");

        var created = await _archives.ExtractHereAsync(archive, None);
        Assert.Equal(_w.P("Out/Docs"), created);
        Assert.Equal("deep", File.ReadAllText(_w.P("Out/Docs/Deep/x.txt")));
        Assert.True(Directory.Exists(_w.P("Out/Docs/Empty")));
        Assert.Equal("Docs (2)", Path.GetFileName(await _archives.ExtractHereAsync(archive, None))); // taken: never merged into
        Assert.Equal(["Docs", "Docs (2)", Path.GetFileName(archive)], Directory.EnumerateFileSystemEntries(_w.P("Out")).Select(Path.GetFileName).Order(StringComparer.Ordinal));
    }

    [AvaloniaTheory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.SevenZip)]
    public async Task Extract_here_gives_several_top_level_items_their_own_folder(ArchiveFormat format)
    {
        var archive = MoveTo(await _archives.CompressAsync(Setup(), format, None), "Out");

        var created = await _archives.ExtractHereAsync(archive, None);
        Assert.Equal(_w.P("Out/Work"), created);
        Assert.Equal("crème", File.ReadAllText(_w.P("Out/Work/café.txt")));
        Assert.Equal("the brief", File.ReadAllText(_w.P("Out/Work/Docs/brief.txt")));
        Assert.Equal(_w.P("Out/Work (2)"), await _archives.ExtractHereAsync(archive, None));
        Assert.Equal(_w.P("Out/Work (3)"), await _archives.ExtractToFolderAsync(archive, _w.P("Out"), None));
        // No staging folder left behind
        Assert.Equal(4, Directory.EnumerateFileSystemEntries(_w.P("Out")).Count());
    }

    [AvaloniaTheory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.SevenZip)]
    public async Task Extracts_entries_to_a_fresh_temp_folder(ArchiveFormat format)
    {
        var archive = await _archives.CompressAsync(Setup(), format, None);

        var temp = await _archives.ExtractToTempAsync(archive, ["Docs/Deep", "a b.txt"], None);
        try
        {
            Assert.StartsWith(Path.GetTempPath(), temp);
            Assert.Equal(["Deep", "a b.txt"], Directory.EnumerateFileSystemEntries(temp).Select(Path.GetFileName).Order(StringComparer.Ordinal));
            Assert.Equal("deep", File.ReadAllText(Path.Combine(temp, "Deep", "x.txt")));
            Assert.NotEqual(temp, await _archives.ExtractToTempAsync(archive, ["a b.txt"], None));
        }
        finally { Directory.Delete(temp, true); }
    }

    [AvaloniaTheory]
    [InlineData(ArchiveFormat.Zip)]
    [InlineData(ArchiveFormat.SevenZip)]
    public async Task Values_survive_a_round_trip(ArchiveFormat format)
    {
        var items = Setup();
        _w.Tag("Team: Red", _w.P("Work/a b.txt"));
        _w.Tag("Team: Blue", _w.P("Work/Docs"));
        _w.Tag("Urgent", _w.P("Work/Docs/Deep/x.txt"), _w.P("Work/café.txt"));
        var archive = MoveTo(await _archives.CompressAsync(items, format, None), "Out");
        Assert.DoesNotContain(await ArchiveService.ListAsync(archive, None), e => e.Name.Contains("orbit")); // the list is hidden

        Directory.Delete(_w.P("Work"), true);
        // Values missing on this computer are created again
        var team = _w.Store.FindTag("Team: Red")!.AttributeId!.Value;
        _w.Store.DeleteAttribute(team);
        Assert.Null(_w.Store.FindTag("Team: Blue"));

        var folder = await _archives.ExtractHereAsync(archive, None);
        Assert.Equal(["Team: Red"], _w.TagsOf(Path.Combine(folder, "a b.txt")));
        Assert.Equal(["Team: Blue"], _w.TagsOf(Path.Combine(folder, "Docs")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(Path.Combine(folder, "Docs", "Deep", "x.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(Path.Combine(folder, "café.txt")));
        Assert.Empty(_w.TagsOf(Path.Combine(folder, "Docs", "brief.txt")));

        // Items taken out of a folder inside the archive keep theirs too; temp copies get none.
        var into = await _archives.ExtractIntoAsync(archive, ["Docs/Deep"], _w.Folder("Elsewhere"), None);
        Assert.Equal([_w.P("Elsewhere/Deep")], into);
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("Elsewhere/Deep/x.txt")));
        var temp = await _archives.ExtractToTempAsync(archive, ["a b.txt"], None);
        Assert.Empty(_w.TagsOf(Path.Combine(temp, "a b.txt")));
        Directory.Delete(temp, true);
    }

    [AvaloniaFact]
    public async Task Reads_values_from_a_zip_made_by_the_WPF_app()
    {
        // The WPF app's format: the value list in the zip's comment, values by full name.
        const string json = """{"version":1,"tags":[{"name":"Client: Acme","color":"#E5484D","icon":"briefcase"},{"name":"Urgent","color":"#F76B15","icon":"tag"}],"items":[{"path":"Plan/plan.txt","tags":["Client: Acme","Urgent"]},{"path":"Plan","tags":["Urgent"]}]}""";
        var archive = _w.P("In/Plan.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create, false, Encoding.UTF8))
        {
            zip.Comment = "orbit-tags:" + json;
            using var w = new StreamWriter(zip.CreateEntry("Plan/plan.txt").Open());
            w.Write("plan");
        }

        Assert.Equal(["Plan", "Plan/plan.txt"], Paths(await ArchiveService.ListAsync(archive, None)));
        var created = await _archives.ExtractHereAsync(archive, None);
        Assert.Equal(_w.P("In/Plan"), created);
        Assert.Equal(["Client: Acme", "Tags: Urgent"], _w.TagsOf(_w.P("In/Plan/plan.txt")));
        Assert.Equal(["Tags: Urgent"], _w.TagsOf(_w.P("In/Plan")));
        Assert.Equal("#E5484D", _w.Store.FindTag("Client: Acme")!.Color);
    }

    [AvaloniaFact]
    public async Task Writes_values_in_the_WPF_apps_format()
    {
        var file = _w.File("Work/plan.txt");
        _w.Tag("Client: Acme", file);
        var archive = await _archives.CompressAsync([file], ArchiveFormat.Zip, None);

        using var zip = ZipFile.OpenRead(archive);
        Assert.StartsWith("orbit-tags:{\"version\":1,\"tags\":[{\"name\":\"Client: Acme\"", zip.Comment);
        Assert.Contains("\"items\":[{\"path\":\"plan.txt\",\"tags\":[\"Client: Acme\"]}]", zip.Comment);
    }

    [AvaloniaFact]
    public async Task Refuses_a_zip_entry_that_would_land_outside_the_folder()
    {
        var archive = _w.P("Deep/In/evil.zip");
        using (var zip = new ZipArchive(File.Create(archive), ZipArchiveMode.Create))
        {
            using (var w = new StreamWriter(zip.CreateEntry("ok.txt").Open())) w.Write("ok");
            using (var w = new StreamWriter(zip.CreateEntry("../evil.txt").Open())) w.Write("evil");
            using (var w = new StreamWriter(zip.CreateEntry("sub/../../../evil2.txt").Open())) w.Write("evil");
        }

        Assert.Equal(["ok.txt"], Paths(await ArchiveService.ListAsync(archive, None))); // not shown either
        var e = await Assert.ThrowsAsync<ArchiveException>(() => _archives.ExtractHereAsync(archive, None));
        Assert.Contains("outside", e.Message);
        await Assert.ThrowsAsync<ArchiveException>(() => _archives.ExtractToTempAsync(archive, ["ok.txt"], None));
        Assert.False(File.Exists(_w.P("Deep/evil.txt")));
        Assert.False(File.Exists(_w.P("evil2.txt")));
        Assert.Equal(["evil.zip"], Directory.EnumerateFileSystemEntries(_w.P("Deep/In")).Select(Path.GetFileName)); // nothing left behind
    }

    [AvaloniaTheory]
    [InlineData("../evil.txt")]
    [InlineData("/abs-evil.txt")]
    public async Task Refuses_a_tar_entry_that_would_land_outside_the_folder(string name)
    {
        var archive = _w.P("Deep/In/evil.tar");
        await using (var tar = new TarWriter(File.Create(archive), TarEntryFormat.Pax, leaveOpen: false))
        {
            foreach (var n in new[] { "ok.txt", name })
                await tar.WriteEntryAsync(new PaxTarEntry(TarEntryType.RegularFile, n) { DataStream = new MemoryStream("x"u8.ToArray()) });
        }

        Assert.Equal(["ok.txt"], Paths(await ArchiveService.ListAsync(archive, None)));
        await Assert.ThrowsAsync<ArchiveException>(() => _archives.ExtractToFolderAsync(archive, _w.P("Deep/In"), None));
        Assert.False(File.Exists(_w.P("Deep/evil.txt")));
        Assert.Equal(["evil.tar"], Directory.EnumerateFileSystemEntries(_w.P("Deep/In")).Select(Path.GetFileName));
    }

    [AvaloniaFact]
    public async Task Damaged_and_password_protected_archives_give_a_message()
    {
        var fake7z = _w.File("In/broken.7z", "not an archive at all");
        var fakeZip = _w.File("In/broken.zip", "not an archive at all");
        Assert.Contains("broken.7z", (await Assert.ThrowsAsync<ArchiveException>(() => ArchiveService.ListAsync(fake7z, None))).Message);
        Assert.Contains("broken.zip", (await Assert.ThrowsAsync<ArchiveException>(() => ArchiveService.ListAsync(fakeZip, None))).Message);

        // An encrypted zip, made with the system's bsdtar
        _w.File("Secret/data.txt", "secret");
        var locked = _w.P("In/locked.zip");
        var tar = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "tar.exe") : "/usr/bin/tar";
        var psi = new System.Diagnostics.ProcessStartInfo(tar) { RedirectStandardError = true, RedirectStandardOutput = true };
        foreach (var a in new[] { "--format", "zip", "--options", "zip:encryption=zipcrypt", "--passphrase", "pw", "-cf", locked, "-C", _w.P("Secret"), "data.txt" })
            psi.ArgumentList.Add(a);
        using (var p = System.Diagnostics.Process.Start(psi)!) await p.WaitForExitAsync();
        Assert.True(File.Exists(locked));
        var e = await Assert.ThrowsAsync<ArchiveException>(() => _archives.ExtractHereAsync(locked, None));
        Assert.Contains("password", e.Message);
        Assert.False(File.Exists(_w.P("In/data.txt")));
    }

    [AvaloniaFact]
    public async Task Cancelling_stops_and_leaves_nothing_behind()
    {
        var items = Setup();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _archives.CompressAsync(items, ArchiveFormat.Zip, cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _archives.CompressAsync(items, ArchiveFormat.SevenZip, cancelled.Token));
        Assert.Equal(3, Directory.EnumerateFileSystemEntries(_w.P("Work")).Count());

        // Midway: a big incompressible file keeps tar (7z) and the zip writer busy for a while.
        var big = _w.P("Big/big.bin");
        var bytes = new byte[48 * 1024 * 1024];
        new Random(1).NextBytes(bytes);
        await File.WriteAllBytesAsync(big, bytes);
        foreach (var format in new[] { ArchiveFormat.SevenZip, ArchiveFormat.Zip })
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _archives.CompressAsync([big], format, cts.Token));
            Assert.Equal(["big.bin"], Directory.EnumerateFileSystemEntries(_w.P("Big")).Select(Path.GetFileName));
        }

        var archive = await _archives.CompressAsync(items, ArchiveFormat.SevenZip, None);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ArchiveService.ListAsync(_w.File("Work/other.7z", "x"), cancelled.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _archives.ExtractHereAsync(archive, cancelled.Token));
        Assert.False(Directory.Exists(_w.P("Work/Work")));
    }

    [AvaloniaFact]
    public void Knows_archives_by_extension_and_maps_item_paths()
    {
        var zip = _w.File("a.zip");
        var iso = _w.File("disk.ISO");
        Assert.True(ArchiveService.IsArchive(zip));
        Assert.True(ArchiveService.IsArchive(iso));
        Assert.False(ArchiveService.IsArchive(_w.File("a.txt")));
        Assert.False(ArchiveService.IsArchive(_w.P("missing.7z")));
        Assert.True(ArchiveService.OpensOnDoubleClick(zip));
        Assert.False(ArchiveService.OpensOnDoubleClick(iso));
        Assert.Equal("photos", ArchiveService.StemOf("photos.tar.gz"));

        var item = ArchiveService.ItemPath(zip, "docs/brief.txt");
        Assert.Equal(Path.Combine(zip, "docs", "brief.txt"), item);
        Assert.Equal("docs/brief.txt", ArchiveService.InnerOf(zip, item));
        Assert.Equal((zip, "docs/brief.txt"), ArchiveService.Locate(item));
        Assert.Equal((zip, ""), ArchiveService.Locate(zip));
        Assert.Null(ArchiveService.Locate(_w.P("a.txt")));
    }
}
