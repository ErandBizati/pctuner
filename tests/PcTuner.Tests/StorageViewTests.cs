using System.Windows;
using PcTuner.App;

namespace PcTuner.Tests;

/// <summary>The Storage page's pure logic: the treemap layout, the scan's output lines, and the page's words.</summary>
public class StorageViewTests
{
    private static void AssertFills(double[] sizes, Rect area)
    {
        var rects = TreemapLayout.Squarify(sizes, area);
        Assert.Equal(sizes.Length, rects.Length);
        double total = sizes.Where(s => s > 0).Sum();
        double covered = 0;
        for (int i = 0; i < rects.Length; i++)
        {
            if (!(sizes[i] > 0))
            {
                Assert.True(rects[i].IsEmpty);
                continue;
            }
            var r = rects[i];
            Assert.False(r.IsEmpty);
            // Inside the area.
            Assert.True(r.Left >= area.Left - 1e-6 && r.Top >= area.Top - 1e-6 && r.Right <= area.Right + 1e-6 && r.Bottom <= area.Bottom + 1e-6, $"block {i} {r} is outside {area}");
            // In proportion to its size.
            double expected = sizes[i] / total * area.Width * area.Height;
            Assert.True(Math.Abs(r.Width * r.Height - expected) <= 1e-6 * area.Width * area.Height + 1e-6, $"block {i}: area {r.Width * r.Height}, expected {expected}");
            covered += r.Width * r.Height;
        }
        // Together they fill it.
        Assert.Equal(area.Width * area.Height, covered, 4);
        // No two overlap.
        for (int i = 0; i < rects.Length; i++)
            for (int j = i + 1; j < rects.Length; j++)
            {
                if (rects[i].IsEmpty || rects[j].IsEmpty) continue;
                var overlap = Rect.Intersect(rects[i], rects[j]);
                Assert.True(overlap.IsEmpty || overlap.Width * overlap.Height < 1e-6, $"blocks {i} and {j} overlap: {overlap}");
            }
    }

    [Fact]
    public void Treemap_fills_the_area_in_proportion_without_overlap()
    {
        AssertFills([6, 6, 4, 3, 2, 2, 1], new Rect(0, 0, 600, 400));
        AssertFills([1], new Rect(10, 20, 300, 50));
        AssertFills([500, 1, 1, 1, 0.5], new Rect(0, 0, 100, 700));
    }

    [Fact]
    public void Treemap_keeps_the_callers_order_and_skips_nothing_sized()
    {
        // Unsorted input with zeros: each size keeps its place, zeros get nothing.
        double[] sizes = [1, 0, 9, 3, -2, 3];
        var rects = TreemapLayout.Squarify(sizes, new Rect(0, 0, 400, 300));
        Assert.True(rects[1].IsEmpty);
        Assert.True(rects[4].IsEmpty);
        Assert.True(rects[2].Width * rects[2].Height > rects[3].Width * rects[3].Height);
        Assert.Equal(rects[3].Width * rects[3].Height, rects[5].Width * rects[5].Height, 6);
        AssertFills(sizes, new Rect(0, 0, 400, 300));
    }

    [Fact]
    public void Treemap_of_many_random_sizes_fills_and_keeps_blocks_near_square()
    {
        var random = new Random(3);
        for (int round = 0; round < 20; round++)
        {
            double[] sizes = [.. Enumerable.Range(0, 1 + random.Next(80)).Select(_ => Math.Exp(random.NextDouble() * 10))];
            var area = new Rect(0, 0, 100 + random.Next(900), 100 + random.Next(600));
            AssertFills(sizes, area);
        }
        // Equal sizes in a square come out square.
        var squares = TreemapLayout.Squarify([1, 1, 1, 1], new Rect(0, 0, 200, 200));
        Assert.All(squares, r => Assert.Equal(1, r.Width / r.Height, 6));
    }

    [Fact]
    public void Treemap_of_nothing_is_empty()
    {
        Assert.Empty(TreemapLayout.Squarify([], new Rect(0, 0, 10, 10)));
        Assert.All(TreemapLayout.Squarify([0, 0], new Rect(0, 0, 10, 10)), r => Assert.True(r.IsEmpty));
        Assert.All(TreemapLayout.Squarify([1, 2], Rect.Empty), r => Assert.True(r.IsEmpty));
        Assert.All(TreemapLayout.Squarify([1, 2], new Rect(0, 0, 0, 10)), r => Assert.True(r.IsEmpty));
    }

    [Fact]
    public void Scan_lines_are_read()
    {
        Assert.Equal(new ScanLine(ScanLineKind.Progress, 120, 4500, 987654321, ""), ScanLine.Parse("progress 120 4500 987654321"));
        Assert.Equal(new ScanLine(ScanLineKind.Done, 0, 0, 0, @"C:\Users\Someone\AppData\Local\PcTuner\drives\C.map"), ScanLine.Parse("done C:\\Users\\Someone\\AppData\\Local\\PcTuner\\drives\\C.map\r"));
        Assert.Equal(new ScanLine(ScanLineKind.Failed, 0, 0, 0, "cancelled"), ScanLine.Parse("failed cancelled"));
        Assert.Equal(ScanLineKind.Failed, ScanLine.Parse("failed").Kind);
        // A path with spaces and other scripts survives as it is.
        Assert.Equal(@"D:\Spiele Ordner\Ünïcødé\W.map", ScanLine.Parse(@"done D:\Spiele Ordner\Ünïcødé\W.map").Text);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("progress 1 2")]
    [InlineData("progress 1 2 x")]
    [InlineData("progress -1 2 3")]
    [InlineData("progress 1 2 3 4")]
    [InlineData("progressive 1 2 3")]
    [InlineData("failedly")]
    [InlineData("Done C:\\x.map")]
    [InlineData("hello")]
    public void Scan_lines_that_do_not_read_are_unknown(string? line) => Assert.Equal(ScanLineKind.Unknown, ScanLine.Parse(line).Kind);

    [Fact]
    public void Drives_are_described()
    {
        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        var mapped = new DriveEntry('C', "System", "NTFS", 1_000_202_039_296, 214L << 30, now.AddDays(-2));
        Assert.Equal("C:  System", mapped.Name);
        Assert.Equal($"{StorageText.Size(1_000_202_039_296)}  ·  {StorageText.Size(214L << 30)} free", mapped.Sizes);
        Assert.Equal("map from 2 days ago", mapped.MapState(now));
        Assert.InRange(mapped.UsedShare, 0.76, 0.78);

        var bare = new DriveEntry('W', "", "NTFS", 0, 0, null);
        Assert.Equal("W:", bare.Name);
        Assert.Equal("size unknown", bare.Sizes);
        Assert.Equal("not scanned", bare.MapState(now));
        Assert.Equal(0, bare.UsedShare);
    }

    [Fact]
    public void Sizes_and_ages_read_as_people_say_them()
    {
        Assert.Equal("0 B", StorageText.Size(0));
        Assert.Equal("0 B", StorageText.Size(-5));
        Assert.Equal("1023 B", StorageText.Size(1023));
        Assert.Equal((1.5).ToString("0.0") + " KB", StorageText.Size(1536));
        Assert.Equal((12.3).ToString("0.0") + " GB", StorageText.Size((long)(12.3 * (1L << 30))));
        Assert.Equal("412 GB", StorageText.Size(412L << 30));
        Assert.Equal((1.25).ToString("0.00") + " TB", StorageText.Size((long)(1.25 * (1L << 40))));

        var now = new DateTime(2026, 12, 15, 12, 0, 0, DateTimeKind.Utc);
        Assert.Equal("just now", StorageText.Age(now.AddSeconds(-20), now));
        Assert.Equal("5 min ago", StorageText.Age(now.AddMinutes(-5), now));
        Assert.Equal("3 h ago", StorageText.Age(now.AddHours(-3), now));
        Assert.Equal("yesterday", StorageText.Age(now.AddHours(-30), now));
        Assert.Equal("4 days ago", StorageText.Age(now.AddDays(-4), now));
        Assert.Equal("3 weeks ago", StorageText.Age(now.AddDays(-22), now));
        Assert.Equal("5 months ago", StorageText.Age(now.AddDays(-155), now));
        Assert.Equal("2 years ago", StorageText.Age(now.AddDays(-800), now));
        Assert.Equal("today", StorageText.AgeShort(now.AddHours(-3), now));
        Assert.Equal("4 d", StorageText.AgeShort(now.AddDays(-4), now));
        Assert.Equal("13 mo", StorageText.AgeShort(now.AddDays(-400), now));
        Assert.Equal("2 yr", StorageText.AgeShort(now.AddDays(-740), now));
    }

    [Fact]
    public void Long_paths_keep_their_drive_and_file_name()
    {
        string path = @"C:\Users\Alex\AppData\Local\Google\Chrome\User Data\Default\Cache\Cache_Data\f_00a3c1";
        Assert.Equal(path, StorageText.Shorten(path, 200));
        string short40 = StorageText.Shorten(path, 40);
        Assert.True(short40.Length <= 40, short40);
        Assert.StartsWith(@"C:\Users\…\", short40);
        Assert.EndsWith(@"\Cache_Data\f_00a3c1", short40);

        // When the first folder does not fit beside the name, the drive alone is kept.
        string pak = @"C:\Program Files (x86)\Steam\steamapps\downloading\1245620\Game\Content\Paks\pakchunk3-Windows.pak";
        string cut = StorageText.Shorten(pak, 42);
        Assert.True(cut.Length <= 42, cut);
        Assert.StartsWith(@"C:\…\", cut);
        Assert.EndsWith("pakchunk3-Windows.pak", cut);

        // A name longer than the room keeps its end.
        string huge = @"C:\" + new string('x', 80) + ".log";
        Assert.True(StorageText.Shorten(huge, 30).Length <= 30);
        Assert.EndsWith(".log", StorageText.Shorten(huge, 30));
    }

    [Fact]
    public void Log_lines_carry_no_account_name()
    {
        Assert.Equal(@"scan failed: %USERPROFILE%\AppData\Local\PcTuner\drives\C.map is locked",
            StorageText.ForLog(@"scan failed: C:\Users\Alex\AppData\Local\PcTuner\drives\C.map is locked", @"C:\Users\Alex"));
        // Case does not matter, and another account's folder is hidden too.
        Assert.Equal(@"%USERPROFILE%\x and %USERPROFILE%\y", StorageText.ForLog(@"c:\users\alex\x and D:\Users\Someone Else\y", @"C:\Users\Alex"));
        // A profile that is not under \Users is still replaced.
        Assert.Equal(@"%USERPROFILE%\Documents", StorageText.ForLog(@"E:\Home\alex\Documents", @"E:\Home\alex"));
        Assert.Equal("storage: scan of W: ended with code 0", StorageText.ForLog("storage: scan of W: ended with code 0", @"C:\Users\Alex"));
        // The real profile, whatever it is called.
        string mine = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.DoesNotContain(System.IO.Path.GetFileName(mine), StorageText.ForLog(System.IO.Path.Combine(mine, "file.txt")), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Explorer_is_given_the_path_quoted_once()
    {
        Assert.Equal("/select,\"C:\\Program Files (x86)\\Steam\"", StorageText.ExplorerArguments(@"C:\Program Files (x86)\Steam"));
        Assert.Equal("/select,\"W:\\\"", StorageText.ExplorerArguments(@"W:\"));
        Assert.Null(StorageText.ExplorerArguments("C:\\a\" /e,\"D:\\"));
        Assert.Null(StorageText.ExplorerArguments(@"\\server\share\x"));
        Assert.Null(StorageText.ExplorerArguments("relative\\path"));
        Assert.Null(StorageText.ExplorerArguments(""));
        Assert.Null(StorageText.ExplorerArguments("C:\\a\nb"));
    }

    [Fact]
    public void A_files_path_is_joined_to_its_folder()
    {
        Assert.Equal(@"C:\pagefile.sys", StorageText.Join(@"C:\", "pagefile.sys"));
        Assert.Equal(@"C:\Windows\explorer.exe", StorageText.Join(@"C:\Windows", "explorer.exe"));
    }
}
