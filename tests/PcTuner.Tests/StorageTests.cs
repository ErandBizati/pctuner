using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using PcTuner.Core.Storage;

namespace PcTuner.Tests;

/// <summary>
/// The drive map (scanner, stored file, <c>--scan</c> arguments) and live writes (change journal records,
/// the tracker's bounds, Restart Manager). Everything is pretend except one scan of a temp folder this test
/// makes itself, one read of C:'s journal for a file it writes itself, and one Restart Manager question about
/// a file it holds open. Nothing outside the test's own temp folders is written.
/// </summary>
public class StorageTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 15, 9, 30, 0, TimeSpan.FromHours(-5));
    private static readonly DriveHeader Header = new('R', 0xA1B2C3D4, "Data", "NTFS", 2_000_000_000_000, 750_000_000_000, Start, TimeSpan.FromSeconds(3.5));

    // ---- a pretend folder tree --------------------------------------------------------------------------------

    private sealed class FakeTree : IDirectoryLister
    {
        public Dictionary<string, List<DirEntry>> Folders { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Refused { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Partial { get; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Listed { get; } = [];
        public Action? OnList { get; set; }

        public FakeTree Add(string path, params DirEntry[] entries)
        {
            Folders[path] = [.. entries];
            return this;
        }

        public ListOutcome List(string path, List<DirEntry> into, CancellationToken token)
        {
            OnList?.Invoke();
            token.ThrowIfCancellationRequested();
            Listed.Add(path);
            if (Refused.Contains(path)) return ListOutcome.Refused;
            if (Folders.TryGetValue(path, out var entries)) into.AddRange(entries);
            return Partial.Contains(path) ? ListOutcome.Incomplete : ListOutcome.Listed;
        }
    }

    private static DirEntry F(string name, long bytes, long time = 0) => new(name, FileAttributes.Normal, 0, bytes, (bytes + 4095) / 4096 * 4096, time);
    private static DirEntry D(string name, long time = 0) => new(name, FileAttributes.Directory, 0, 0, 0, time);
    private static DirEntry Junction(string name) => new(name, FileAttributes.Directory | FileAttributes.ReparsePoint, 0xA0000003, 0, 0, 0);
    private static DirEntry FileSymlink(string name) => new(name, FileAttributes.Normal | FileAttributes.ReparsePoint, 0xA000000C, 4096, 4096, 0);

    private static DriveMap Scan(FakeTree tree, int perFolder = 30, CancellationToken token = default, Action<ScanProgress>? progress = null) =>
        new DriveScanner(tree, perFolder).Scan(@"R:\", "R:", Header, progress, token);

    // ---- map building ---------------------------------------------------------------------------------------

    [Fact]
    public void Folder_totals_roll_up_to_every_parent()
    {
        var tree = new FakeTree()
            .Add(@"R:\", D("a", 100), D("b", 50), F("top.bin", 1000, 10))
            .Add(@"R:\a", D("deep", 0), F("a1", 200, 20), F("a2", 300, 30))
            .Add(@"R:\a\deep", F("d1", 5000, 999))
            .Add(@"R:\b");
        var map = Scan(tree);

        Assert.Equal(4, map.Folders.Count);
        for (int i = 1; i < map.Folders.Count; i++) Assert.True(map.Folders[i].Parent < i);

        var root = map.Root;
        Assert.Equal("R:", root.Name);
        Assert.Equal(6500, root.TotalBytes);
        Assert.Equal(4, root.FileCount);
        Assert.Equal(3, root.FolderCount);
        Assert.Equal(999, root.NewestChange);

        int a = map.Find(@"R:\a");
        Assert.Equal(5500, map.Folders[a].TotalBytes);
        Assert.Equal(3, map.Folders[a].FileCount);
        Assert.Equal(1, map.Folders[a].FolderCount);
        Assert.Equal(999, map.Folders[a].NewestChange);
        Assert.Equal(["a2", "a1"], map.Folders[a].Files.Select(f => f.Name));

        int b = map.Find(@"R:\b");
        Assert.Equal(0, map.Folders[b].TotalBytes);
        Assert.Equal(50, map.Folders[b].NewestChange); // its own time, as its parent listed it

        Assert.Equal(@"R:\a\deep", map.PathOf(map.Find(@"R:\a\deep")));
        Assert.Equal(@"R:\", map.PathOf(0));
        Assert.Equal(-1, map.Find(@"R:\nothing"));
        Assert.Equal(-1, map.Find(@"Q:\a"));
        Assert.Equal([a, b], map.ChildrenOf(0)); // largest first
        Assert.Equal(4096 + 4096 + 4096 + 8192, root.AllocatedBytes);
    }

    [Fact]
    public void Only_the_largest_files_of_a_folder_are_kept_and_the_rest_are_counted()
    {
        var files = Enumerable.Range(1, 50).Select(i => F($"f{i:00}", i)).Reverse().ToArray();
        var map = Scan(new FakeTree().Add(@"R:\", files));

        var root = map.Root;
        Assert.Equal(30, root.Files.Count);
        Assert.Equal(Enumerable.Range(21, 30).Reverse().Select(i => (long)i), root.Files.Select(f => f.Bytes));
        Assert.Equal(20, root.RestCount);
        Assert.Equal(Enumerable.Range(1, 20).Sum(), root.RestBytes);
        Assert.Equal(50, root.FileCount);
        Assert.Equal(Enumerable.Range(1, 50).Sum(), root.TotalBytes);
        Assert.Equal(root.AllocatedBytes, root.Files.Sum(f => f.AllocatedBytes) + root.RestAllocatedBytes);
    }

    [Fact]
    public void Files_of_the_same_size_are_kept_by_name_whatever_order_they_are_listed_in()
    {
        var map = Scan(new FakeTree().Add(@"R:\", F("c", 5), F("a", 5), F("b", 5)), perFolder: 2);
        Assert.Equal(["a", "b"], map.Root.Files.Select(f => f.Name));
        Assert.Equal(1, map.Root.RestCount);
    }

    [Fact]
    public void Links_are_recorded_with_size_zero_and_never_entered()
    {
        var tree = new FakeTree()
            .Add(@"R:\", Junction("Documents and Settings"), D("real"), FileSymlink("link.txt"),
                new DirEntry("OneDrive", FileAttributes.Directory | FileAttributes.ReparsePoint, 0x9000601A, 0, 0, 0))
            .Add(@"R:\real", F("x", 10))
            .Add(@"R:\OneDrive", F("cloud.docx", 70))
            .Add(@"R:\Documents and Settings", F("must-not-be-read", 1_000_000));
        var map = Scan(tree);

        Assert.DoesNotContain(@"R:\Documents and Settings", tree.Listed);
        var link = map.Folders[map.Find(@"R:\Documents and Settings")];
        Assert.True(link.IsLink);
        Assert.Equal(0, link.TotalBytes);
        Assert.Equal(1, map.Links);

        var file = Assert.Single(map.Root.Files);
        Assert.True(file.Link);
        Assert.Equal(0, file.Bytes);

        // A cloud folder is a reparse point too, but not a link to somewhere else: it is entered and counted.
        Assert.Contains(@"R:\OneDrive", tree.Listed);
        Assert.Equal(80, map.Root.TotalBytes);
    }

    [Fact]
    public void Refused_and_half_listed_folders_are_marked_and_counted()
    {
        var tree = new FakeTree().Add(@"R:\", D("secret"), D("half"), F("a", 1)).Add(@"R:\half", F("b", 2));
        tree.Refused.Add(@"R:\secret");
        tree.Partial.Add(@"R:\half");
        var map = Scan(tree);

        Assert.Equal(1, map.RefusedFolders);
        Assert.True(map.Folders[map.Find(@"R:\secret")].IsRefused);
        Assert.Equal(FolderFlags.Incomplete, map.Folders[map.Find(@"R:\half")].Flags);
        Assert.Equal(3, map.Root.TotalBytes);
    }

    [Fact]
    public void A_name_that_is_not_one_part_of_a_path_is_never_stored_but_its_bytes_count()
    {
        var tree = new FakeTree().Add(@"R:\", F(@"a\b", 500), F("ok", 1), D(".."), D("x:y"));
        var map = Scan(tree);

        Assert.Equal(["ok"], map.Root.Files.Select(f => f.Name));
        Assert.Equal(1, map.Root.RestCount);
        Assert.Equal(501, map.Root.TotalBytes);
        Assert.Single(map.Folders);
        Assert.True(map.Root.Flags.HasFlag(FolderFlags.Incomplete));
        Assert.Equal([@"R:\"], tree.Listed);
    }

    [Fact]
    public void A_cancelled_scan_stops_and_says_so()
    {
        var tree = new FakeTree().Add(@"R:\", D("a"), D("b")).Add(@"R:\a").Add(@"R:\b");
        using var cancel = new CancellationTokenSource();
        tree.OnList = () =>
        {
            if (tree.Listed.Count == 1) cancel.Cancel();
        };
        Assert.ThrowsAny<OperationCanceledException>(() => Scan(tree, token: cancel.Token));
        Assert.Single(tree.Listed);
    }

    [Fact]
    public void Progress_ends_with_the_whole_count()
    {
        var tree = new FakeTree().Add(@"R:\", D("a"), F("x", 7)).Add(@"R:\a", F("y", 3), F("z", 1));
        var seen = new List<ScanProgress>();
        Scan(tree, progress: seen.Add);
        Assert.Equal(new ScanProgress(2, 3, 11), seen[^1]);
    }

    [Fact]
    public void A_map_is_built_only_once()
    {
        var builder = new DriveMapBuilder("R:");
        builder.Build(Header);
        Assert.Throws<InvalidOperationException>(() => builder.Build(Header));
        Assert.Throws<ArgumentOutOfRangeException>(() => new DriveMapBuilder("R:").AddFolder(5, "x", 0));
    }

    // ---- the stored file ------------------------------------------------------------------------------------

    private static DriveMap Sample()
    {
        var tree = new FakeTree()
            .Add(@"R:\", D("Users", 132_000_000_000_000_000), D("zz"), Junction("link"), F("pagefile.sys", 17_179_869_184, 133_000_000_000_000_000), FileSymlink("sym"))
            .Add(@"R:\Users", F("naïve café 日本.txt", 12345, 133_100_000_000_000_000), F("yy", 1))
            .Add(@"R:\zz");
        tree.Refused.Add(@"R:\zz");
        return Scan(tree);
    }

    private static void SameMap(DriveMap expected, DriveMap actual)
    {
        Assert.Equal(expected.Header, actual.Header);
        Assert.Equal(expected.Folders.Count, actual.Folders.Count);
        Assert.Equal(expected.RefusedFolders, actual.RefusedFolders);
        Assert.Equal(expected.Links, actual.Links);
        for (int i = 0; i < expected.Folders.Count; i++)
        {
            var e = expected.Folders[i];
            var a = actual.Folders[i];
            Assert.Equal((e.Name, e.Parent, e.Flags, e.TotalBytes, e.AllocatedBytes, e.FileCount, e.FolderCount, e.NewestChange, e.RestCount, e.RestBytes, e.RestAllocatedBytes),
                (a.Name, a.Parent, a.Flags, a.TotalBytes, a.AllocatedBytes, a.FileCount, a.FolderCount, a.NewestChange, a.RestCount, a.RestBytes, a.RestAllocatedBytes));
            Assert.Equal(e.Files, a.Files);
        }
    }

    [Fact]
    public void A_map_comes_back_exactly_as_it_was_saved()
    {
        using var folder = new TempFolder();
        var map = Sample();
        string path = folder.File(@"drives\R.map");

        var saved = DriveMapFile.Save(map, path);
        Assert.True(saved.Saved, saved.Problem);
        Assert.Equal(0, saved.DroppedFiles);
        Assert.False(File.Exists(path + ".new"));

        var loaded = DriveMapFile.Load(path, 'r');
        Assert.Null(loaded.Problem);
        SameMap(map, loaded.Map!);
        Assert.Equal(Start, loaded.Map!.Header.ScanStarted);
        Assert.Equal(Start.Offset, loaded.Map.Header.ScanStarted.Offset);
        Assert.Equal("naïve café 日本.txt", loaded.Map.Folders[loaded.Map.Find(@"R:\Users")].Files[0].Name);

        // Saving again swaps the new map in.
        Assert.True(DriveMapFile.Save(map, path).Saved);
        Assert.Null(DriveMapFile.Load(path).Problem);
        Assert.Equal(["R.map"], Directory.GetFiles(Path.GetDirectoryName(path)!).Select(Path.GetFileName));
    }

    [Fact]
    public void The_map_path_is_in_the_data_folders_drives_folder()
    {
        Assert.EndsWith(@"\drives\C.map", DriveMapFile.PathFor('c'));
    }

    private static byte[] Saved(TempFolder folder, DriveMap? map = null)
    {
        string path = folder.File("orig.map");
        Assert.True(DriveMapFile.Save(map ?? Sample(), path).Saved);
        return File.ReadAllBytes(path);
    }

    private static DriveMapLoad LoadBytes(TempFolder folder, byte[] bytes, long maxBytes = DriveMapFile.MaxBytes)
    {
        string path = folder.File("test.map");
        File.WriteAllBytes(path, bytes);
        return DriveMapFile.Load(path, null, maxBytes);
    }

    private static void Rehash(byte[] bytes)
    {
        BinaryPrimitives.WriteInt64LittleEndian(bytes.AsSpan(16), bytes.Length - DriveMapFile.HeaderBytes);
        SHA256.HashData(bytes.AsSpan(DriveMapFile.HeaderBytes), bytes.AsSpan(24, 32));
    }

    [Fact]
    public void A_damaged_map_is_refused_with_a_reason()
    {
        using var folder = new TempFolder();
        byte[] good = Saved(folder);

        byte[] flipped = (byte[])good.Clone();
        flipped[^10] ^= 0x40;
        Assert.Contains("checksum", LoadBytes(folder, flipped).Problem);

        Assert.Contains("cut short", LoadBytes(folder, good[..(good.Length / 2)]).Problem);
        Assert.Contains("cut short", LoadBytes(folder, good[..20]).Problem);
        Assert.Contains("cut short", LoadBytes(folder, []).Problem);
        Assert.Contains("not a drive map", LoadBytes(folder, Encoding.UTF8.GetBytes(new string('x', 200))).Problem);
        Assert.Null(LoadBytes(folder, [.. good, 0]).Map);
        Assert.Contains("larger", LoadBytes(folder, good, maxBytes: good.Length - 1).Problem);
        Assert.Contains("no map", DriveMapFile.Load(folder.File("missing.map")).Problem);
        Assert.Contains("another drive", DriveMapFile.Load(folder.File("orig.map"), 'C').Problem);
    }

    [Fact]
    public void A_map_from_a_newer_build_is_refused_as_newer()
    {
        using var folder = new TempFolder();
        byte[] bytes = Saved(folder);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), DriveMapFile.Version + 1);
        var load = LoadBytes(folder, bytes);
        Assert.Null(load.Map);
        Assert.Contains("newer", load.Problem);
    }

    [Theory]
    [InlineData("zz", "..")]
    [InlineData("zz", @"a\")]
    [InlineData("yy", "a/")]
    [InlineData("yy", "a:")]
    public void A_name_that_would_change_a_path_is_refused_even_with_a_correct_checksum(string name, string replacement)
    {
        using var folder = new TempFolder();
        byte[] bytes = Saved(folder);
        int at = bytes.AsSpan(DriveMapFile.HeaderBytes).IndexOf(Encoding.UTF8.GetBytes(name)) + DriveMapFile.HeaderBytes;
        Encoding.UTF8.GetBytes(replacement).CopyTo(bytes, at);
        Rehash(bytes);
        var load = LoadBytes(folder, bytes);
        Assert.Null(load.Map);
        Assert.Equal("the file is damaged", load.Problem);
    }

    [Fact]
    public void Extra_or_missing_bytes_behind_a_correct_checksum_are_refused_without_throwing()
    {
        using var folder = new TempFolder();
        byte[] good = Saved(folder);

        byte[] longer = [.. good, 1, 2, 3];
        Rehash(longer);
        Assert.Equal("the file is damaged", LoadBytes(folder, longer).Problem);

        for (int cut = DriveMapFile.HeaderBytes; cut < good.Length; cut += 7)
        {
            byte[] shorter = good[..cut];
            Rehash(shorter);
            Assert.Null(LoadBytes(folder, shorter).Map);
        }

        var random = new Random(7);
        for (int i = 0; i < 50; i++)
        {
            byte[] noise = (byte[])good.Clone();
            for (int k = 0; k < 4; k++) noise[random.Next(DriveMapFile.HeaderBytes, noise.Length)] = (byte)random.Next(256);
            Rehash(noise);
            _ = DriveMapFile.Parse(noise); // must not throw, whatever it decides
        }
    }

    [Fact]
    public void A_map_over_the_size_cap_drops_its_smallest_files_and_keeps_every_total()
    {
        using var folder = new TempFolder();
        var builder = new DriveMapBuilder("R:");
        long size = 1;
        for (int f = 0; f < 120; f++)
        {
            int index = builder.AddFolder(0, $"folder {f}", 0);
            builder.SetFiles(index, [.. Enumerable.Range(0, 30).Select(i => new MapFile($"a rather long file name number {i}.dat", size++ * 3, 4096, 0, false))]);
        }
        var map = builder.Build(Header);

        string path = folder.File("capped.map");
        long cap = 60_000;
        var saved = DriveMapFile.Save(map, path, cap);
        Assert.True(saved.Saved, saved.Problem);
        Assert.True(saved.DroppedFiles > 0);
        Assert.True(new FileInfo(path).Length <= cap);

        var loaded = DriveMapFile.Load(path, 'R', cap).Map!;
        Assert.Equal(saved.DroppedFiles, loaded.DroppedFiles);
        long keptBefore = map.Folders.Sum(f => f.Files.Count), keptAfter = loaded.Folders.Sum(f => f.Files.Count);
        Assert.Equal(keptBefore - saved.DroppedFiles, keptAfter);
        for (int i = 0; i < map.Folders.Count; i++)
        {
            var before = map.Folders[i];
            var after = loaded.Folders[i];
            Assert.Equal(before.TotalBytes, after.TotalBytes);
            Assert.Equal(before.Files.Count + before.RestCount, after.Files.Count + after.RestCount);
            Assert.Equal(before.Files.Sum(x => x.Bytes) + before.RestBytes, after.Files.Sum(x => x.Bytes) + after.RestBytes);
        }
        // What was dropped is smaller than anything kept.
        long smallestKept = loaded.Folders.SelectMany(f => f.Files).Min(f => f.Bytes);
        var keptSizes = loaded.Folders.SelectMany(f => f.Files).Select(f => f.Bytes).ToHashSet();
        Assert.All(map.Folders.SelectMany(f => f.Files).Where(f => !keptSizes.Contains(f.Bytes)), f => Assert.True(f.Bytes < smallestKept));

        Assert.False(DriveMapFile.Save(map, folder.File("tiny.map"), 2000).Saved);
        Assert.False(File.Exists(folder.File("tiny.map")));
    }

    [Fact]
    public void The_size_cap_holds_for_a_map_of_many_folders_whose_remainders_grow_when_files_are_dropped()
    {
        using var folder = new TempFolder();
        var builder = new DriveMapBuilder("R:");
        for (int f = 0; f < 30_000; f++)
        {
            int index = builder.AddFolder(0, $"f{f}", 0);
            builder.SetFiles(index, [new MapFile("small", 200 + f % 50, 4096, 0, false), new MapFile("large", 1_000_000 + f, 1_003_520, 0, false)]);
        }
        var map = builder.Build(Header);

        string whole = folder.File("whole.map");
        Assert.True(DriveMapFile.Save(map, whole).Saved);
        long cap = new FileInfo(whole).Length * 8 / 10;

        string path = folder.File("capped.map");
        var saved = DriveMapFile.Save(map, path, cap);
        Assert.True(saved.Saved, saved.Problem);
        Assert.True(new FileInfo(path).Length <= cap);
        var loaded = DriveMapFile.Load(path, 'R', cap).Map!;
        Assert.Equal(map.Root.TotalBytes, loaded.Root.TotalBytes);
        Assert.All(loaded.Folders.Skip(1), f => Assert.Equal(2, f.Files.Count + f.RestCount));
    }

    [Fact]
    public void A_map_is_neither_written_nor_read_through_a_link()
    {
        using var folder = new TempFolder();
        string real = folder.File("real");
        Directory.CreateDirectory(real);
        string link = folder.File("drives");
        MakeJunction(link, real);

        var save = DriveMapFile.Save(Sample(), Path.Combine(link, "R.map"));
        Assert.False(save.Saved);
        Assert.Contains("link", save.Problem);
        Assert.Empty(Directory.GetFiles(real));

        File.WriteAllBytes(Path.Combine(real, "R.map"), Saved(folder));
        Assert.Contains("link", DriveMapFile.Load(Path.Combine(link, "R.map")).Problem);

        Directory.CreateDirectory(folder.File("dir.map"));
        Assert.False(DriveMapFile.Save(Sample(), folder.File("dir.map")).Saved);
        Assert.False(File.Exists(folder.File("dir.map.new")));
    }

    [Fact]
    public void A_save_that_fails_after_writing_its_new_file_removes_it()
    {
        using var folder = new TempFolder();
        string path = folder.File("R.map");
        Assert.True(DriveMapFile.Save(Sample(), path).Saved);
        File.SetAttributes(path, FileAttributes.ReadOnly); // the swap is refused
        try
        {
            var save = DriveMapFile.Save(Sample(), path);
            Assert.False(save.Saved);
            Assert.False(File.Exists(path + ".new"));
            Assert.Null(DriveMapFile.Load(path).Problem); // the old map is still there and whole
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    // ---- --scan arguments -----------------------------------------------------------------------------------

    [Theory]
    [InlineData("C:", true)]
    [InlineData("w:", true)]
    [InlineData("C", false)]
    [InlineData(@"C:\", false)]
    [InlineData("CC:", false)]
    [InlineData("C:\n", false)]
    [InlineData("1:", false)]
    [InlineData("é:", false)]
    [InlineData(" C:", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_drive_is_exactly_a_letter_and_a_colon(string? text, bool ok) => Assert.Equal(ok, ScanCommand.IsDriveLetter(text));

    [Fact]
    public void Scan_arguments_are_read_strictly()
    {
        static bool Fixed(char c) => c is 'C' or 'W';
        using var folder = new TempFolder();
        string good = folder.File("C.map");

        var request = ScanCommand.Parse(["c:"], Fixed, out _)!;
        Assert.Equal('C', request.Drive);
        Assert.EndsWith(@"\drives\C.map", request.OutPath);

        Assert.Equal(new ScanRequest('W', good), ScanCommand.Parse(["W:", "--out", good], Fixed, out _));

        Assert.Null(ScanCommand.Parse([], Fixed, out string problem));
        Assert.Null(ScanCommand.Parse(["P:"], Fixed, out problem));
        Assert.Contains("not a fixed local drive", problem);
        Assert.Null(ScanCommand.Parse(["C:", "--out"], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--to", good], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--out", good, "extra"], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--out", @"..\C.map"], Fixed, out problem));
        Assert.Contains("--out was refused", problem);

        // --parent, before or after --out, each at most once.
        Assert.Equal(new ScanRequest('W', good, 4242), ScanCommand.Parse(["W:", "--out", good, "--parent", "4242"], Fixed, out _));
        Assert.Equal(new ScanRequest('W', good, 4242), ScanCommand.Parse(["W:", "--parent", "4242", "--out", good], Fixed, out _));
        Assert.Equal(4242, ScanCommand.Parse(["C:", "--parent", "4242"], Fixed, out _)!.Parent);
        Assert.Null(ScanCommand.Parse(["C:", "--parent", "1", "--parent", "2"], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--out", good, "--out", good], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--parent"], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--parent", "5", "--out"], Fixed, out _));
        Assert.Null(ScanCommand.Parse(["C:", "--parent", "0"], Fixed, out problem));
        Assert.Contains("--parent must be a process id", problem);
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData("4242", 4242)]
    [InlineData("2147483647", int.MaxValue)]
    [InlineData("0", null)]
    [InlineData("-5", null)]
    [InlineData("+5", null)]
    [InlineData(" 5", null)]
    [InlineData("5 ", null)]
    [InlineData("0x10", null)]
    [InlineData("1e3", null)]
    [InlineData("5.0", null)]
    [InlineData("2147483648", null)]
    [InlineData("99999999999", null)]
    [InlineData("\u0663", null)] // an Arabic-Indic digit three
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_parent_is_digits_only_and_above_0(string? text, int? pid) => Assert.Equal(pid, ScanCommand.ParsePid(text));

    [Fact]
    public void Only_one_scan_writes_a_map_at_a_time()
    {
        using var folder = new TempFolder();
        string path = folder.File(@"maps\C.map");
        using (var first = ScanCommand.Hold(path, out string? problem))
        {
            Assert.NotNull(first);
            Assert.Null(problem);
            Assert.Null(ScanCommand.Hold(path, out problem));
            Assert.Equal(ScanCommand.AlreadyRunning, problem);

            // A second scan process is told so before it scans anything.
            var output = new StringWriter();
            Assert.Equal(ScanCommand.ExitFailed, ScanCommand.Run(["C:", "--out", path], output, CancellationToken.None));
            Assert.Equal($"failed {ScanCommand.AlreadyRunning}", output.ToString().Trim());

            // Another map can be written meanwhile.
            using var other = ScanCommand.Hold(folder.File(@"maps\D.map"), out _);
            Assert.NotNull(other);
        }
        // The lock goes with the scan that held it (Hold waits a moment for a lock being removed).
        using var again = ScanCommand.Hold(path, out string? after);
        Assert.NotNull(again);
        Assert.Null(after);
    }

    [Fact]
    public void A_scan_whose_parent_has_already_gone_stops_at_once_and_writes_nothing()
    {
        using var folder = new TempFolder();
        string path = folder.File("C.map");
        using var gone = Process.Start(new ProcessStartInfo("cmd.exe", "/c exit 0") { UseShellExecute = false, CreateNoWindow = true })!;
        gone.WaitForExit();
        int pid = gone.Id;

        var output = new StringWriter();
        var clock = Stopwatch.StartNew();
        ProcessPriorityClass priority;
        using (var self = Process.GetCurrentProcess()) priority = self.PriorityClass;
        Assert.Equal(ScanCommand.ExitCancelled, ScanCommand.Run(["C:", "--out", path, "--parent", pid.ToString(System.Globalization.CultureInfo.InvariantCulture)], output, CancellationToken.None));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"took {clock.Elapsed}");
        Assert.EndsWith("failed cancelled", output.ToString().Trim());
        Assert.DoesNotContain("progress", output.ToString()); // nothing was scanned
        // Nor was this process put into background mode, which would slow every test after it.
        using (var self = Process.GetCurrentProcess()) Assert.Equal(priority, self.PriorityClass);
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".new"));
    }

    [Theory]
    [InlineData(@"relative\C.map")]
    [InlineData(@"\C.map")]
    [InlineData(@"C:C.map")]
    [InlineData(@"C:\maps\..\Windows\C.map")]
    [InlineData(@"C:\maps\.\C.map")]
    [InlineData(@"\\server\share\C.map")]
    [InlineData(@"\\?\C:\maps\C.map")]
    [InlineData(@"\\.\C:\maps\C.map")]
    [InlineData(@"C:/maps/C.map")]
    [InlineData(@"C:\maps\C.map:stream")]
    [InlineData(@"C:\maps\C.txt")]
    [InlineData(@"C:\maps\.map")]
    [InlineData(@"C:\maps\NUL.map")]
    [InlineData(@"C:\maps\COM1.map")]
    [InlineData(@"C:\maps\C.map.")]
    [InlineData(@"C:\maps\C*.map")]
    [InlineData(@"C:\maps\")]
    [InlineData("")]
    public void An_output_path_that_is_not_a_plain_local_map_file_is_refused(string path) => Assert.NotNull(ScanCommand.OutProblem(path));

    [Fact]
    public void An_output_path_in_a_real_folder_of_ones_own_is_accepted_and_one_through_a_link_is_not()
    {
        using var folder = new TempFolder();
        Assert.Null(ScanCommand.OutProblem(folder.File("C.map")));
        Assert.Null(ScanCommand.OutProblem(folder.File(@"not\made\yet\C.map")));

        string real = folder.File("real");
        Directory.CreateDirectory(real);
        MakeJunction(folder.File("link"), real);
        Assert.Contains("link", ScanCommand.OutProblem(folder.File(@"link\C.map")));

        Directory.CreateDirectory(folder.File("dir.map"));
        Assert.NotNull(ScanCommand.OutProblem(folder.File("dir.map")));
    }

    [Fact]
    public void Scan_mode_with_bad_arguments_says_failed_and_scans_nothing()
    {
        var output = new StringWriter();
        Assert.Equal(ScanCommand.ExitBadArguments, ScanCommand.Run([@"C:\"], output, CancellationToken.None));
        Assert.StartsWith("failed ", output.ToString());
        Assert.Single(output.ToString().TrimEnd().Split('\n'));
    }

    // ---- a real scan of a folder this test makes --------------------------------------------------------------

    [Fact]
    public void A_real_scan_records_a_junction_and_does_not_enter_it()
    {
        using var folder = new TempFolder();
        Directory.CreateDirectory(folder.File(@"tree\sub\deeper"));
        Directory.CreateDirectory(folder.File("target"));
        File.WriteAllBytes(folder.File(@"tree\top.bin"), new byte[3000]);
        File.WriteAllBytes(folder.File(@"tree\sub\a.bin"), new byte[1000]);
        File.WriteAllBytes(folder.File(@"tree\sub\deeper\b.bin"), new byte[500]);
        File.WriteAllBytes(folder.File(@"target\inside.bin"), new byte[1_000_000]);
        MakeJunction(folder.File(@"tree\jump"), folder.File("target"));

        using var lister = new WindowsDirectoryLister();
        var map = new DriveScanner(lister).Scan(folder.File("tree"), "T:", Header with { Drive = 'T' });

        Assert.Equal(4500, map.Root.TotalBytes);
        Assert.Equal(3, map.Root.FileCount);
        Assert.Equal(3, map.Root.FolderCount);
        Assert.Equal(1, map.Links);
        Assert.Equal(0, map.RefusedFolders);
        var jump = map.Folders[map.Find(@"T:\jump")];
        Assert.True(jump.IsLink);
        Assert.Equal(0, jump.TotalBytes);
        Assert.Equal(0, jump.FileCount);
        Assert.Equal(["top.bin"], map.Root.Files.Select(f => f.Name));
        Assert.True(map.Root.NewestChange > DateTime.UtcNow.AddHours(-1).ToFileTimeUtc());
        Assert.Equal(500, map.Folders[map.Find(@"T:\sub\deeper")].TotalBytes);
    }

    [Fact]
    public void A_folder_that_does_not_exist_is_refused_not_thrown()
    {
        using var lister = new WindowsDirectoryLister();
        var into = new List<DirEntry>();
        Assert.Equal(ListOutcome.Refused, lister.List(Path.Combine(Path.GetTempPath(), "pctuner-none-" + Guid.NewGuid().ToString("N")), into, CancellationToken.None));
        Assert.Empty(into);
    }

    private static void MakeJunction(string link, string target)
    {
        using var made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        made.WaitForExit();
        Assert.True(made.ExitCode == 0 && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint), "the junction could not be created");
    }

    // ---- change journal records ------------------------------------------------------------------------------

    private static byte[] V2(ulong file, ulong parent, long usn, long time, uint reason, uint attributes = 0x20, int length = 64)
    {
        byte[] r = new byte[length];
        BinaryPrimitives.WriteUInt32LittleEndian(r, (uint)length);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4), 2);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(8), file);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(16), parent);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(24), usn);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(32), time);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(40), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(52), attributes);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(58), 60);
        return r;
    }

    private static byte[] V3(ulong fileLow, ulong fileHigh, ulong parentLow, long usn, long time, uint reason, uint attributes = 0x20)
    {
        byte[] r = new byte[80];
        BinaryPrimitives.WriteUInt32LittleEndian(r, 80);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(4), 3);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(8), fileLow);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(16), fileHigh);
        BinaryPrimitives.WriteUInt64LittleEndian(r.AsSpan(24), parentLow);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(40), usn);
        BinaryPrimitives.WriteInt64LittleEndian(r.AsSpan(48), time);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(56), reason);
        BinaryPrimitives.WriteUInt32LittleEndian(r.AsSpan(68), attributes);
        BinaryPrimitives.WriteUInt16LittleEndian(r.AsSpan(74), 76);
        return r;
    }

    private static byte[] Output(long next, params byte[][] records)
    {
        byte[] head = new byte[8];
        BinaryPrimitives.WriteInt64LittleEndian(head, next);
        return [.. head, .. records.SelectMany(r => r)];
    }

    [Fact]
    public void Version_2_and_3_records_are_read_field_by_field()
    {
        var list = new List<UsnRecord>();
        Assert.True(UsnRecords.ParseReadOutput(Output(9999,
            V2(0x0005000000001234, 0x0001000000000005, 4096, 133_000_000_000_000_000, 0x102),
            V3(0x77, 0x88, 0x99, 8192, 133_000_000_100_000_000, 0x80000200, 0x10)), list, out long next));

        Assert.Equal(9999, next);
        Assert.Equal(2, list.Count);
        Assert.Equal(new UsnRecord(2, new FileRef(0x0005000000001234), new FileRef(0x0001000000000005), 4096, 133_000_000_000_000_000, 0x102, 0x20), list[0]);
        Assert.Equal(new UsnRecord(3, new FileRef(0x77, 0x88), new FileRef(0x99, 0), 8192, 133_000_000_100_000_000, 0x80000200, 0x10), list[1]);
        Assert.False(list[0].IsFolder);
        Assert.True(list[1].IsFolder);
    }

    [Fact]
    public void Unknown_versions_are_stepped_over_and_a_broken_record_ends_the_reading()
    {
        byte[] v4 = new byte[48];
        BinaryPrimitives.WriteUInt32LittleEndian(v4, 48);
        BinaryPrimitives.WriteUInt16LittleEndian(v4.AsSpan(4), 4);

        var list = new List<UsnRecord>();
        Assert.Equal(2, UsnRecords.Parse(Output(0, V2(1, 0, 0, 0, 1), v4, V2(2, 0, 0, 0, 1))[8..], list));

        byte[] tooShort = V2(3, 0, 0, 0, 1, length: 64);
        BinaryPrimitives.WriteUInt32LittleEndian(tooShort, 40); // shorter than a version 2 header
        list.Clear();
        Assert.Equal(1, UsnRecords.Parse([.. V2(1, 0, 0, 0, 1), .. tooShort, .. V2(2, 0, 0, 0, 1)], list));

        byte[] pastEnd = V2(4, 0, 0, 0, 1);
        BinaryPrimitives.WriteUInt32LittleEndian(pastEnd, 4000);
        list.Clear();
        Assert.Equal(0, UsnRecords.Parse(pastEnd, list));

        byte[] zero = new byte[64];
        list.Clear();
        Assert.Equal(1, UsnRecords.Parse([.. V2(1, 0, 0, 0, 1), .. zero], list));

        list.Clear();
        Assert.Equal(0, UsnRecords.Parse(V2(1, 0, 0, 0, 1)[..30], list));
        Assert.False(UsnRecords.ParseReadOutput(new byte[7], list, out _));
    }

    [Theory]
    [InlineData(0x00000100u, "created")]
    [InlineData(0x00000102u, "created, written")]
    [InlineData(0x00000001u, "written")]
    [InlineData(0x00000004u, "written")]
    [InlineData(0x00000020u, "written")]
    [InlineData(0x00001000u, "renamed")]
    [InlineData(0x00002000u, "renamed")]
    [InlineData(0x80000200u, "deleted")]
    [InlineData(0x00008000u, "attributes")]
    [InlineData(0x00000800u, "attributes")]
    [InlineData(0x00200000u, "attributes")]
    [InlineData(0x80000000u, "closed")]
    [InlineData(0x0000B302u, "created, written, renamed, deleted, attributes")]
    public void Reasons_are_said_in_plain_words(uint reason, string words) => Assert.Equal(words, UsnReasons.Words(reason));

    // ---- the tracker: aggregation, lookups, bounds ------------------------------------------------------------

    private sealed class FakeResolver : IFileResolver
    {
        public Dictionary<FileRef, ResolvedFile> Files { get; } = [];
        public List<FileRef> Asked { get; } = [];

        public ResolvedFile? Resolve(FileRef id)
        {
            Asked.Add(id);
            return Files.TryGetValue(id, out var f) ? f : null;
        }
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static long At(int secondsAgo) => Now.AddSeconds(-secondsAgo).UtcDateTime.ToFileTimeUtc();

    private static UsnRecord Rec(ulong id, uint reason, int secondsAgo = 1, ulong parent = 5, uint attributes = 0x20) =>
        new(2, new FileRef(id), new FileRef(parent), 0, At(secondsAgo), reason, attributes);

    [Fact]
    public void Records_for_one_file_are_gathered_into_one_change()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\logs\app.log", 4096, false);
        var tracker = new ChangeTracker(resolver);
        tracker.Add([Rec(1, 0x100, 9), Rec(1, 0x2, 3), Rec(1, 0x80000002, 5)]);
        tracker.Resolve();

        var change = Assert.Single(tracker.Current(Now));
        Assert.Equal(@"C:\logs\app.log", change.Path);
        Assert.Equal(ChangeKinds.Created | ChangeKinds.Written, change.Kinds);
        Assert.Equal("created, written", change.What);
        Assert.Equal(3, change.Count);
        Assert.Equal(Now.AddSeconds(-3), change.Last);
        Assert.Equal(4096, change.Bytes);
        Assert.False(change.Gone);
    }

    [Fact]
    public void Lookups_per_poll_are_capped_newest_first_and_the_rest_wait()
    {
        var resolver = new FakeResolver();
        for (ulong i = 1; i <= 10; i++) resolver.Files[new FileRef(i)] = new ResolvedFile($@"C:\f{i}", (long)i, false);
        var tracker = new ChangeTracker(resolver, resolvePerPoll: 3);
        tracker.Add([.. Enumerable.Range(1, 10).Select(i => Rec((ulong)i, 0x2, secondsAgo: 20 - i))]);

        tracker.Resolve();
        Assert.Equal([new FileRef(10), new FileRef(9), new FileRef(8)], resolver.Asked);
        Assert.Equal(7, tracker.Pending);
        Assert.Equal(3, tracker.Current(Now).Count);

        tracker.Resolve();
        tracker.Resolve();
        tracker.Resolve();
        Assert.Equal(0, tracker.Pending);
        Assert.Equal(10, tracker.Current(Now).Count);
        Assert.Equal(10, resolver.Asked.Distinct().Count());
    }

    [Fact]
    public void A_file_found_once_is_not_looked_up_again_until_it_is_renamed()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\a.txt", 1, false);
        var tracker = new ChangeTracker(resolver, resolvePerPoll: 1);
        // Another file takes the one lookup each time, so the first is served from what is known.
        resolver.Files[new FileRef(2)] = new ResolvedFile(@"C:\b.txt", 1, false);
        resolver.Files[new FileRef(3)] = new ResolvedFile(@"C:\c.txt", 1, false);

        tracker.Add([Rec(1, 0x2)]);
        tracker.Resolve();
        tracker.Add([Rec(1, 0x2), Rec(2, 0x2, 0)]);
        tracker.Resolve();
        Assert.Equal([new FileRef(1), new FileRef(2)], resolver.Asked);
        Assert.Equal(@"C:\a.txt", tracker.Current(Now).Single(c => c.Path!.EndsWith("a.txt")).Path);

        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\renamed.txt", 1, false);
        tracker.Add([Rec(1, 0x2000)]);
        tracker.Resolve();
        Assert.Equal(new FileRef(1), resolver.Asked[^1]);
        Assert.Contains(tracker.Current(Now), c => c.Path == @"C:\renamed.txt" && c.What == "written, renamed");
    }

    [Fact]
    public void A_file_gone_before_its_lookup_shows_its_folder_and_is_not_looked_up_again()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(50)] = new ResolvedFile(@"C:\Temp", 0, true);
        var tracker = new ChangeTracker(resolver);

        tracker.Add([Rec(1, 0x100, parent: 50)]);
        tracker.Resolve();
        var change = Assert.Single(tracker.Current(Now));
        Assert.True(change.Gone);
        Assert.Null(change.Path);
        Assert.Equal(@"C:\Temp", change.Folder);
        Assert.Null(change.Bytes);
        Assert.Equal(1, tracker.GoneIds);

        int asked = resolver.Asked.Count;
        tracker.Add([Rec(1, 0x2, parent: 50)]);
        tracker.Resolve();
        Assert.Equal(asked, resolver.Asked.Count);
    }

    [Fact]
    public void A_file_deleted_after_it_was_found_keeps_its_path()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\Temp\x.tmp", 10, false);
        var tracker = new ChangeTracker(resolver);
        tracker.Add([Rec(1, 0x100)]);
        tracker.Resolve();
        tracker.Add([Rec(1, 0x80000200, 0)]);
        tracker.Resolve();

        var change = Assert.Single(tracker.Current(Now));
        Assert.Equal(@"C:\Temp\x.tmp", change.Path);
        Assert.True(change.Gone);
        Assert.Equal("created, deleted", change.What);
        Assert.Single(resolver.Asked);
    }

    [Fact]
    public void A_file_Windows_will_not_open_is_shown_as_refused_not_gone_and_not_asked_about_again()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = ResolvedFile.NotAllowed;
        resolver.Files[new FileRef(50)] = new ResolvedFile(@"C:\ProgramData\Secret", 0, true);
        var tracker = new ChangeTracker(resolver);
        tracker.Add([Rec(1, 0x2, parent: 50)]);
        tracker.Resolve();

        var change = Assert.Single(tracker.Current(Now));
        Assert.True(change.Refused);
        Assert.False(change.Gone);
        Assert.Null(change.Path);
        Assert.Equal(@"C:\ProgramData\Secret", change.Folder);
        Assert.Equal(0, tracker.GoneIds);
        Assert.Equal(1, tracker.RefusedIds);

        int asked = resolver.Asked.Count;
        tracker.Add([Rec(1, 0x2, 0, parent: 50)]);
        tracker.Resolve();
        Assert.Equal(asked, resolver.Asked.Count);
        Assert.True(Assert.Single(tracker.Current(Now)).Refused);
    }

    [Fact]
    public void Folders_are_left_out()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(2)] = new ResolvedFile(@"C:\folder", 0, true);
        var tracker = new ChangeTracker(resolver);
        tracker.Add([Rec(1, 0x100, attributes: 0x10), Rec(2, 0x8000, attributes: 0)]);
        tracker.Resolve();
        Assert.Empty(tracker.Current(Now));
        Assert.Equal([new FileRef(2)], resolver.Asked);
        Assert.Equal(0, tracker.Tracked);
    }

    [Fact]
    public void Changes_older_than_the_window_are_forgotten()
    {
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\old", 1, false);
        resolver.Files[new FileRef(2)] = new ResolvedFile(@"C:\new", 1, false);
        var tracker = new ChangeTracker(resolver, keep: TimeSpan.FromMinutes(5));
        tracker.Add([Rec(1, 0x2, secondsAgo: 301), Rec(2, 0x2, secondsAgo: 299)]);
        tracker.Resolve();
        Assert.Equal([@"C:\new"], tracker.Current(Now).Select(c => c.Path));
        Assert.Equal(1, tracker.Tracked);
    }

    [Fact]
    public void Memory_stays_bounded_however_many_files_change()
    {
        var resolver = new FakeResolver();
        for (ulong i = 1; i <= 5000; i++) resolver.Files[new FileRef(i)] = new ResolvedFile($@"C:\f{i}", 1, false);
        var tracker = new ChangeTracker(resolver, resolvePerPoll: 200, maxTracked: 300, maxCached: 400);
        for (int round = 0; round < 25; round++)
        {
            tracker.Add([.. Enumerable.Range(round * 200 + 1, 200).Select(i => Rec((ulong)i, 0x2, 0))]);
            tracker.Resolve();
            Assert.True(tracker.Tracked <= 300);
            Assert.True(tracker.CachedPaths <= 400);
            Assert.True(tracker.LastLookups <= 200);
        }
        Assert.True(tracker.Current(Now).Count <= 300);

        var gone = new ChangeTracker(new FakeResolver(), maxCached: 100);
        gone.Add([.. Enumerable.Range(1, 2000).Select(i => Rec((ulong)i, 0x2, 0, parent: 0))]);
        for (int i = 0; i < 20; i++) gone.Resolve();
        Assert.True(gone.GoneIds <= 100);
    }

    [Fact]
    public void A_bounded_cache_drops_the_oldest_first()
    {
        var cache = new BoundedCache<int, string>(3);
        for (int i = 1; i <= 5; i++) cache.Set(i, $"v{i}");
        Assert.Equal(3, cache.Count);
        Assert.False(cache.Contains(1));
        Assert.False(cache.Contains(2));
        Assert.Equal("v5", cache.Get(5));

        for (int i = 0; i < 100; i++)
        {
            cache.Remove(5);
            cache.Set(5, "again");
        }
        Assert.True(cache.Count <= 3);
        Assert.Equal("again", cache.Get(5));
    }

    // ---- the journal reader: wrap, a new journal, no journal --------------------------------------------------

    private sealed class FakeJournal : IJournalSource
    {
        public JournalState State;
        public int QueryError;
        public Queue<(byte[]? Output, int Error)> Reads { get; } = new();
        public List<(long Start, ulong Id)> Asked { get; } = [];

        public bool Query(out JournalState state, out int error)
        {
            state = State;
            error = QueryError;
            return QueryError == 0;
        }

        public bool Read(long start, ulong journalId, Span<byte> buffer, out int got, out int error)
        {
            Asked.Add((start, journalId));
            var (output, e) = Reads.Count > 0 ? Reads.Dequeue() : (Output(start), 0);
            got = 0;
            error = e;
            if (output is null) return false;
            output.CopyTo(buffer);
            got = output.Length;
            return true;
        }
    }

    [Fact]
    public void Reading_starts_at_the_newest_record_and_continues_where_it_stopped()
    {
        var source = new FakeJournal { State = new JournalState(7, 100, 5000) };
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\a", 3, false);
        var journal = new ChangeJournal('c', source, resolver);
        Assert.Null(journal.Problem);
        Assert.Equal('C', journal.Drive);

        source.Reads.Enqueue((Output(5200, V2(1, 5, 5000, At(1), 0x2)), 0));
        var changes = journal.Poll(Now);
        Assert.Equal((5000L, 7UL), source.Asked[0]);
        Assert.Equal((5200L, 7UL), source.Asked[1]); // read again from where the first read ended: nothing more
        Assert.Equal(@"C:\a", Assert.Single(changes).Path);
        Assert.Equal(1, journal.LastRecords);

        journal.Poll(Now);
        Assert.Equal(5200, source.Asked[^1].Start);
        Assert.Equal(0, journal.Restarts);
    }

    [Fact]
    public void A_journal_that_wrapped_or_was_made_again_is_read_from_its_newest_record()
    {
        var source = new FakeJournal { State = new JournalState(7, 100, 5000) };
        var resolver = new FakeResolver();
        resolver.Files[new FileRef(1)] = new ResolvedFile(@"C:\a", 3, false);
        var journal = new ChangeJournal('C', source, resolver);
        source.Reads.Enqueue((Output(5100, V2(1, 5, 5000, At(1), 0x2)), 0));
        journal.Poll(Now);

        // Wrapped: the record to continue from was overwritten.
        source.State = new JournalState(7, 90_000, 100_000);
        source.Reads.Enqueue((null, 1181));
        journal.Poll(Now);
        Assert.Equal(1, journal.Restarts);
        Assert.Null(journal.Problem);
        journal.Poll(Now);
        Assert.Equal((100_000L, 7UL), source.Asked[^1]);
        Assert.Single(journal.Tracker.Current(Now)); // same journal: what was seen is kept

        // Deleted and made again: a new id, and what was gathered belongs to the old one.
        source.State = new JournalState(8, 0, 300);
        source.Reads.Enqueue((null, 87));
        journal.Poll(Now);
        Assert.Equal(2, journal.Restarts);
        Assert.Empty(journal.Tracker.Current(Now));
        journal.Poll(Now);
        Assert.Equal((300L, 8UL), source.Asked[^1]);
    }

    [Theory]
    [InlineData(1179, "no change journal on this drive")]
    [InlineData(1178, "no change journal on this drive")]
    [InlineData(1, "this drive does not keep a change journal")]
    [InlineData(5, "Windows refused to read this drive's change journal")]
    [InlineData(999, "the change journal could not be read (error 999)")]
    public void A_drive_without_a_readable_journal_says_why_and_polls_nothing(int error, string problem)
    {
        var source = new FakeJournal { QueryError = error };
        var journal = new ChangeJournal('D', source, new FakeResolver());
        Assert.Equal(problem, journal.Problem);
        Assert.Empty(journal.Poll(Now));
        Assert.Empty(source.Asked);
    }

    [Fact]
    public void A_journal_deleted_while_being_read_says_so()
    {
        var source = new FakeJournal { State = new JournalState(7, 0, 10) };
        var journal = new ChangeJournal('C', source, new FakeResolver());
        source.QueryError = 1179;
        source.Reads.Enqueue((null, 1179));
        Assert.Empty(journal.Poll(Now));
        Assert.Equal("no change journal on this drive", journal.Problem);
    }

    [Fact]
    public void Reads_that_keep_failing_while_the_journal_answers_are_a_problem_until_one_works()
    {
        var source = new FakeJournal { State = new JournalState(7, 0, 10) };
        var journal = new ChangeJournal('C', source, new FakeResolver());
        for (int i = 1; i < ChangeJournal.FailedReadsBeforeProblem; i++)
        {
            source.Reads.Enqueue((null, 5));
            journal.Poll(Now);
            Assert.Null(journal.Problem); // once or twice is a wrap or a new journal
        }
        source.Reads.Enqueue((null, 5));
        journal.Poll(Now);
        Assert.Equal($"the change journal could not be read (error 5, {ChangeJournal.FailedReadsBeforeProblem} polls in a row)", journal.Problem);
        source.Reads.Enqueue((null, 5));
        journal.Poll(Now);
        Assert.NotNull(journal.Problem);
        Assert.Equal(ChangeJournal.FailedReadsBeforeProblem + 1, journal.Restarts);

        journal.Poll(Now); // a read that works
        Assert.Null(journal.Problem);
        source.Reads.Enqueue((null, 5));
        journal.Poll(Now);
        Assert.Null(journal.Problem); // counted afresh

        // A journal that was gone says so, and when it comes back that is a fresh start, not a read failure.
        source.QueryError = 1179;
        for (int i = 0; i < 4; i++)
        {
            source.Reads.Enqueue((null, 1179));
            journal.Poll(Now);
        }
        Assert.Equal("no change journal on this drive", journal.Problem);
        source.QueryError = 0;
        source.Reads.Enqueue((null, 1181));
        journal.Poll(Now);
        Assert.Null(journal.Problem);
    }

    [Fact]
    public void A_journal_that_comes_back_clears_its_problem()
    {
        var source = new FakeJournal { State = new JournalState(7, 0, 10) };
        var journal = new ChangeJournal('C', source, new FakeResolver());
        source.QueryError = 1178;
        source.Reads.Enqueue((null, 1178));
        journal.Poll(Now);
        Assert.Equal("no change journal on this drive", journal.Problem);

        source.QueryError = 0;
        source.State = new JournalState(9, 0, 40);
        source.Reads.Enqueue((null, 87));
        journal.Poll(Now);
        Assert.Null(journal.Problem);
        journal.Poll(Now);
        Assert.Equal((40L, 9UL), source.Asked[^1]);
    }

    [Fact]
    public void Drives_that_cannot_have_a_journal_are_refused_in_words()
    {
        using var notALetter = ChangeJournal.Open('1');
        Assert.Equal("not a drive letter", notALetter.Problem);
        Assert.Empty(notALetter.Poll(Now));

        // A letter with no drive behind it is not a fixed drive.
        char? free = "BJKLMNOQRSTUVXYZ".Cast<char?>().FirstOrDefault(c => !Directory.Exists($"{c}:\\"));
        if (free is { } letter)
        {
            using var none = ChangeJournal.Open(letter);
            Assert.NotNull(none.Problem);
        }
    }

    [Fact]
    public void A_file_written_now_shows_up_in_the_real_journal_of_the_system_drive()
    {
        char drive = char.ToUpperInvariant(Path.GetTempPath()[0]);
        using var journal = ChangeJournal.Open(drive);
        if (journal.Problem is not null) return; // not NTFS here; nothing to read
        using var folder = new TempFolder();
        string name = $"written-{Guid.NewGuid():N}.bin";
        File.WriteAllBytes(folder.File(name), new byte[12345]);

        FileChange? seen = null;
        for (int i = 0; i < 20 && seen is null; i++)
        {
            seen = journal.Poll(DateTimeOffset.Now).FirstOrDefault(c => c.Path?.EndsWith(name, StringComparison.OrdinalIgnoreCase) == true);
            if (seen is null) Thread.Sleep(100);
        }
        Assert.NotNull(seen);
        Assert.Contains("created", seen.What);
        Assert.Contains("written", seen.What);
        Assert.Equal(12345, seen.Bytes);
        Assert.False(seen.Gone);
    }

    // ---- who has it open ------------------------------------------------------------------------------------

    [Fact]
    public void Restart_Manager_names_this_process_for_a_file_it_holds_open()
    {
        using var folder = new TempFolder();
        string path = folder.File("held.txt");
        using (var held = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite))
        {
            var users = FileUsers.WhoHasItOpen(path);
            Assert.Contains(users, u => u.ProcessId == Environment.ProcessId);
        }
        Assert.Empty(FileUsers.WhoHasItOpen(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative.txt")]
    [InlineData("C:\\nothing-here-" + "\0")]
    [InlineData(@"C:\does\not\exist\at\all.txt")]
    public void Who_has_it_open_answers_nobody_rather_than_failing(string path) => Assert.Empty(FileUsers.WhoHasItOpen(path));
}
