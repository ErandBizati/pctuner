using PcTuner.Core;
using PcTuner.Core.Frames;
using PcTuner.Core.Metrics;

namespace PcTuner.Tests;

/// <summary>Ids in and out, what each metric reads from a snapshot, and the search box.</summary>
public class MetricCatalogTests
{
    private const long Gb = 1L << 30;

    private static Snapshot Pc()
    {
        var s = Scenario.Snap(cpu: 25, gpu: 40, processes:
        [
            Scenario.Process(1, "chrome.exe", cpu: 3, gpu: 2), Scenario.Process(2, "Chrome.exe", cpu: 2), Scenario.Process(3, "Game.exe", cpu: 10, gpu: 60, vramGb: 4),
        ]);
        s.Cpu.DpcPercent = 1.5;
        s.Cpu.InterruptPercent = 0.5;
        s.Gpus[0].TemperatureC = 71;
        s.Disks.Add(new DiskInfo { Name = "1", ActivePercent = 9 });
        s.Disks.Add(new DiskInfo { Name = "2 D: E:", WriteBytesPerSec = 4096 });
        s.Network = new NetworkInfo { Adapter = "Ethernet", ReceiveBytesPerSec = 1000, SendBytesPerSec = 200 };
        s.Frames = new FrameInfo { Program = "Game.exe", Fps = 120, LowFps = 80, FrameMsP99 = 14, Stutters = 2 };
        return s;
    }

    private static double? Read(string id, Snapshot s) => MetricCatalog.TryParse(id, out var metric) ? metric.Read(s) : throw new Xunit.Sdk.XunitException($"{id} did not parse");

    // --- ids that are accepted ---

    [Theory]
    [InlineData("cpu.total")]
    [InlineData("cpu.core.0")]
    [InlineData("cpu.core.63")]
    [InlineData("cpu.clock")]
    [InlineData("cpu.dpc")]
    [InlineData("cpu.switches")]
    [InlineData("cpu.limit")]
    [InlineData("mem.used")]
    [InlineData("mem.available")]
    [InlineData("mem.commit")]
    [InlineData("mem.faults")]
    [InlineData("gpu.0.util")]
    [InlineData("gpu.3.vram")]
    [InlineData("gpu.0.temp")]
    [InlineData("gpu.0.power")]
    [InlineData("gpu.0.fan")]
    [InlineData("gpu.0.encode")]
    [InlineData("gpu.0.decode")]
    [InlineData("disk.C.busy")]
    [InlineData("disk.Z.read")]
    [InlineData("disk.0.write")]
    [InlineData("disk.31.busy")]
    [InlineData("net.recv")]
    [InlineData("net.send")]
    [InlineData("frames.fps")]
    [InlineData("frames.low")]
    [InlineData("frames.p99")]
    [InlineData("frames.stutters")]
    [InlineData("self.cpu")]
    [InlineData("app:chrome.exe:cpu")]
    [InlineData("app:chrome.exe:gpu")]
    [InlineData("app:chrome.exe:private")]
    [InlineData("app:chrome.exe:workingset")]
    [InlineData("app:chrome.exe:vram")]
    [InlineData("app:chrome.exe:handles")]
    [InlineData("app:chrome.exe:read")]
    [InlineData("app:chrome.exe:write")]
    [InlineData("app:chrome.exe:faults")]
    [InlineData("app:chrome.exe:processes")]
    [InlineData("app:Memory Compression:private")]
    [InlineData("app:My App (x86) v2.1_final-[beta].exe:cpu")]
    [InlineData("app:Überwachung.exe:cpu")]
    [InlineData("app:微信.exe:private")]
    public void A_real_id_parses_to_itself_with_every_field_filled(string id)
    {
        Assert.True(MetricCatalog.TryParse(id, out var metric));
        Assert.Equal(id, metric.Id);
        Assert.NotEqual("", metric.Name);
        Assert.NotEqual("", metric.Unit);
        Assert.NotEqual("", metric.Group);
        Assert.NotEqual("", metric.Keywords);
        Assert.EndsWith(".", metric.About);
        Assert.DoesNotContain('\n', metric.About);
    }

    // --- ids that are refused ---

    private static readonly string?[] Refused =
    [
        null,
        "",
        " ",
        "cpu",
        "cpu.",
        "cpu.total ",
        " cpu.total",
        "CPU.TOTAL",
        "cpu.total\n",
        "cpu.total\0",
        "cpu.nonsense",
        "cpu.core",
        "cpu.core.",
        "cpu.core.-1",
        "cpu.core.64",
        "cpu.core.007",
        "cpu.core.1e1",
        "cpu.core.+1",
        "cpu.core.99999999999999999999",
        "cpu.core.٣",            // an Arabic-Indic digit
        "cpu.core.３",            // a full-width digit
        "cpu.core.1.2",
        "gpu.4.util",
        "gpu.0.nonsense",
        "gpu.util",
        "gpu..util",
        "disk.c.busy",           // one spelling only: the letter as Windows shows it
        "disk.CC.busy",
        "disk.32.busy",
        "disk.C:.busy",
        "disk.C.busy.extra",
        "disk..\\..busy",
        "../../etc/passwd",
        "..",
        "app:",
        "app::cpu",
        "app:chrome.exe",
        "app:chrome.exe:",
        "app:chrome.exe:CPU",
        "app:chrome.exe:cpu ",
        "app:chrome.exe:nonsense",
        "APP:chrome.exe:cpu",
        "app:.:cpu",
        "app:..:cpu",
        "app:...:cpu",
        "app:..\\secret.exe:cpu",
        "app:../secret.exe:cpu",
        "app:C:\\Windows\\notepad.exe:cpu",
        "app:folder/notepad.exe:cpu",
        "app:folder\\notepad.exe:cpu",
        "app:a:b.exe:cpu",        // a colon inside the name (a drive, or an alternate data stream)
        "app:notepad.exe::$DATA:cpu",
        "app: notepad.exe:cpu",
        "app:notepad.exe :cpu",
        "app:notepad.:cpu",
        "app:note\tpad.exe:cpu",
        "app:note\npad.exe:cpu",
        "app:note\0pad.exe:cpu",
        "app:note\u007fpad.exe:cpu",
        "app:note*.exe:cpu",
        "app:note?.exe:cpu",
        "app:\"note\".exe:cpu",
        "app:<note>.exe:cpu",
        "app:a|b.exe:cpu",
        "app:folder\u2215notepad.exe:cpu",  // division slash, looks like /
        "app:folder\u2044notepad.exe:cpu",  // fraction slash
        "app:folder\uff0fnotepad.exe:cpu",  // full-width slash
        "app:folder\uff3cnotepad.exe:cpu",  // full-width backslash
        "app:folder\u29f5notepad.exe:cpu",  // reverse solidus operator
        "app:C\uff1anotepad.exe:cpu",       // full-width colon
        "app:C\ua789notepad.exe:cpu",       // modifier letter colon
        "app:\u2024\u2024:cpu",             // two one-dot leaders, looks like ..
        "app:\uff0e\uff0e:cpu",             // two full-width full stops
        "app:note\u200bpad.exe:cpu",        // zero-width space
        "app:note\u00a0pad.exe:cpu",        // no-break space
        "app:exe.\u202egpj:cpu",            // right-to-left override
        "app:note\ufeffpad.exe:cpu",        // byte order mark
        "app:\ud83d\ude00.exe:cpu",         // an emoji (a surrogate pair)
        "app:\ud800.exe:cpu",               // half of a surrogate pair
    ];

    [Fact]
    public void Anything_else_is_refused()
    {
        foreach (string? id in Refused)
        {
            Assert.False(MetricCatalog.TryParse(id, out var metric), id);
            Assert.Null(metric);
        }
        Assert.True(Refused.Length > 70);
    }

    [Fact]
    public void An_id_may_be_96_characters_and_no_more()
    {
        string longest = "app:" + new string('a', MetricCatalog.MaxProgramNameLength) + ":workingset";
        Assert.Equal(MetricCatalog.MaxIdLength, longest.Length);
        Assert.True(MetricCatalog.TryParse(longest, out _));

        Assert.False(MetricCatalog.TryParse("app:" + new string('a', MetricCatalog.MaxProgramNameLength + 1) + ":cpu", out _));
        Assert.False(MetricCatalog.TryParse("app:" + new string('a', 100_000) + ":cpu", out _));
        Assert.False(MetricCatalog.TryParse(new string('.', 5_000_000), out _));
    }

    [Fact]
    public void No_text_at_all_makes_the_parser_throw()
    {
        // Every character once, in the places an id has them. The answer does not matter; not throwing does.
        for (int c = 0; c <= char.MaxValue; c++)
        {
            string odd = ((char)c).ToString();
            MetricCatalog.TryParse(odd, out _);
            MetricCatalog.TryParse("cpu.core." + odd, out _);
            MetricCatalog.TryParse("disk." + odd + ".busy", out _);
            bool program = MetricCatalog.TryParse("app:a" + odd + "b.exe:cpu", out var metric);
            if (program) Assert.Equal("a" + odd + "b.exe", metric!.Program);
        }
    }

    [Fact]
    public void A_program_id_gives_back_its_file_name_and_measure()
    {
        Assert.True(MetricCatalog.TryParseProgram("app:Discord.exe:workingset", out string? program, out var measure));
        Assert.Equal("Discord.exe", program);
        Assert.Equal(ProgramMeasure.WorkingSet, measure);
        Assert.False(MetricCatalog.TryParseProgram("cpu.total", out _, out _));

        foreach (var each in Enum.GetValues<ProgramMeasure>())
        {
            Assert.True(MetricCatalog.TryParse($"app:x.exe:{MetricCatalog.MeasureText(each)}", out var metric));
            Assert.Equal(each, metric.Measure);
        }
        Assert.Equal(MetricCatalog.MeasureCount, Enum.GetValues<ProgramMeasure>().Length);
    }

    // --- what the metrics read ---

    [Fact]
    public void System_metrics_read_the_snapshot()
    {
        var s = Pc();
        Assert.Equal(25, Read("cpu.total", s));
        Assert.Equal(25, Read("cpu.core.15", s));
        Assert.Null(Read("cpu.core.16", s)); // this PC has 16
        Assert.Equal(4000, Read("cpu.clock", s));
        Assert.Equal(2.0, Read("cpu.dpc", s)); // DPC and interrupts together
        Assert.Null(Read("cpu.switches", s));
        Assert.Null(Read("cpu.temp", s));
        Assert.Equal(16.0 * Gb, Read("mem.used", s));
        Assert.Equal(16.0 * Gb, Read("mem.available", s));
        Assert.Equal(20.0 * Gb, Read("mem.commit", s));
        Assert.Equal(40, Read("gpu.0.util", s));
        Assert.Equal(4.0 * Gb, Read("gpu.0.vram", s));
        Assert.Equal(71, Read("gpu.0.temp", s));
        Assert.Null(Read("gpu.0.power", s));
        Assert.Null(Read("gpu.1.util", s));
        Assert.Equal(1000, Read("net.recv", s));
        Assert.Equal(120, Read("frames.fps", s));
        Assert.Equal(80, Read("frames.low", s));
        Assert.Equal(14, Read("frames.p99", s));
        Assert.Equal(2, Read("frames.stutters", s));
    }

    [Fact]
    public void A_disk_is_known_by_its_first_letter_or_by_its_number_when_it_has_none()
    {
        var s = Pc();
        Assert.Equal(5, Read("disk.C.busy", s));     // "0 C:"
        Assert.Equal(9, Read("disk.1.busy", s));     // "1"
        Assert.Equal(4096, Read("disk.D.write", s)); // "2 D: E:"
        Assert.Null(Read("disk.E.write", s));
        Assert.Null(Read("disk.0.busy", s));         // disk 0 has a letter, so it is not known by its number

        var ids = MetricCatalog.SystemMetrics(s).Select(m => m.Id).ToList();
        Assert.Contains("disk.C.read", ids);
        Assert.Contains("disk.1.queue", ids);
        Assert.Contains("disk.D.busy", ids);
        Assert.DoesNotContain("disk.E.busy", ids);
    }

    [Fact]
    public void Without_the_part_it_reads_from_a_metric_has_no_value_rather_than_zero()
    {
        var bare = new Snapshot();
        foreach (string id in new[] { "mem.used", "mem.commit", "gpu.0.util", "disk.C.busy", "net.recv", "frames.fps", "cpu.clock", "app:chrome.exe:cpu", "app:chrome.exe:processes" })
            Assert.Null(Read(id, bare));
    }

    [Fact]
    public void A_program_is_every_process_of_that_file_name_added_up_whatever_its_case()
    {
        var s = Pc();
        Assert.Equal(5, Read("app:chrome.exe:cpu", s));
        Assert.Equal(5, Read("app:CHROME.EXE:cpu", s));
        Assert.Equal(2, Read("app:chrome.exe:processes", s));
        Assert.Equal(2.0 * Gb, Read("app:chrome.exe:private", s));
        Assert.Equal(4.0 * Gb, Read("app:Game.exe:vram", s));
        Assert.Null(Read("app:notepad.exe:cpu", s));
        Assert.Null(Read("app:notepad.exe:processes", s));

        // The untrimmed list is the one that counts when there is one.
        s.AllProcesses = [.. s.Processes, Scenario.Process(9, "chrome.exe", cpu: 1)];
        Assert.Equal(6, Read("app:chrome.exe:cpu", s));
    }

    [Fact]
    public void The_system_list_for_a_pc_has_no_duplicates_stays_in_bounds_and_every_id_parses()
    {
        var s = Pc();
        s.Cpu.CorePercent = new double[500];
        for (int i = 0; i < 9; i++) s.Gpus.Add(new GpuInfo());
        for (int i = 0; i < 40; i++) s.Disks.Add(new DiskInfo { Name = $"{i + 3} {(char)('F' + i % 20)}:" });
        s.Disks.Add(new DiskInfo { Name = "_Total" });
        s.Disks.Add(new DiskInfo { Name = "" });

        var all = MetricCatalog.SystemMetrics(s);
        Assert.Equal(MetricCatalog.MaxSystemMetrics, all.Count);
        Assert.Equal(all.Count, all.Select(m => m.Id).Distinct().Count());
        Assert.All(all, m => Assert.True(MetricCatalog.TryParse(m.Id, out var parsed) && parsed.Id == m.Id, m.Id));
        Assert.Equal(MetricCatalog.MaxCores, all.Count(m => m.Id.StartsWith("cpu.core.")));
        Assert.DoesNotContain(all, m => m.Id.StartsWith("gpu.4."));
    }

    [Fact]
    public void The_wire_form_never_carries_a_value_that_is_not_a_number()
    {
        Assert.True(MetricCatalog.TryParse("cpu.total", out var metric));
        Assert.Equal(12.5, metric.ToInfo(12.5).Latest);
        Assert.Null(metric.ToInfo(null).Latest);
        Assert.Null(metric.ToInfo(double.NaN).Latest);
        Assert.Null(metric.ToInfo(double.PositiveInfinity).Latest);
    }

    // --- search ---

    private static List<MetricInfo> Everything()
    {
        var s = Pc();
        var all = MetricCatalog.SystemMetrics(s).Select(m => m.ToInfo(null)).ToList();
        foreach (string program in new[] { "chrome.exe", "Game.exe", "Framework Helper.exe" })
            foreach (var measure in Enum.GetValues<ProgramMeasure>()) all.Add(MetricCatalog.Program(program, measure).ToInfo(null));
        return all;
    }

    private static List<string> Find(string text, int limit = 10) => [.. MetricCatalog.Search(text, Everything(), limit).Select(m => m.Id)];

    [Fact]
    public void Gpu_temp_finds_the_cards_temperature_first_and_not_the_processors()
    {
        var found = Find("gpu temp");
        Assert.Equal("gpu.0.temp", found[0]);
        Assert.DoesNotContain("cpu.temp", found);
        Assert.DoesNotContain("gpu.0.util", found);
    }

    [Fact]
    public void Chrome_mem_finds_chromes_memory_and_not_the_pcs()
    {
        var found = Find("chrome mem");
        Assert.Equal(["app:chrome.exe:private", "app:chrome.exe:workingset", "app:chrome.exe:vram"], found);
    }

    [Fact]
    public void Ram_finds_memory_and_not_frames_or_programs_that_merely_contain_the_letters()
    {
        var found = Find("ram", 50);
        Assert.Equal("mem.used", found[0]);
        Assert.Contains("mem.available", found);
        Assert.Contains("app:chrome.exe:private", found);
        Assert.DoesNotContain(found, id => id.StartsWith("frames."));
        Assert.DoesNotContain("app:Framework Helper.exe:cpu", found);
        Assert.DoesNotContain("cpu.total", found);
    }

    [Fact]
    public void Page_file_finds_commit_and_the_page_file()
    {
        var found = Find("page file");
        Assert.Contains("mem.commit", found);
        Assert.Contains("mem.pagefile", found);
        Assert.Contains("mem.limit", found);
        Assert.All(found, id => Assert.StartsWith("mem.", id));
        Assert.Equal(found, Find("pagefile").Intersect(found)); // one word or two, the same metrics
    }

    [Fact]
    public void A_typed_id_or_the_start_of_one_comes_first()
    {
        Assert.Equal("cpu.core.3", Find("cpu.core.3")[0]);
        Assert.Equal("cpu.total", Find("cpu")[0]);
        Assert.Equal("cpu.total", Find("CPU.TOT")[0]);
        Assert.Equal("disk.C.busy", Find("disk c")[0]);
        Assert.Equal("app:Game.exe:cpu", Find("app:game.exe:cpu")[0]);
    }

    [Fact]
    public void Part_of_a_word_is_enough_and_every_word_must_find_something()
    {
        Assert.Equal("frames.fps", Find("fram fp")[0]);
        Assert.Equal("net.recv", Find("downl")[0]);
        Assert.Contains("gpu.0.encode", Find("stream"));
        Assert.All(Find("game", 50), id => Assert.True(id.StartsWith("app:Game.exe:") || id == "frames.fps", id));
        Assert.Empty(Find("gpu xyzzy"));
        Assert.Empty(Find("qqqq"));
    }

    [Fact]
    public void Search_is_bounded_and_does_not_mind_bad_input()
    {
        var all = Everything();
        Assert.Equal(3, MetricCatalog.Search("", all, 3).Count);              // nothing typed: the start of the list
        Assert.Equal(all[0].Id, MetricCatalog.Search("   ", all, 3)[0].Id);
        Assert.Equal(MetricSearch.MaxResults, MetricCatalog.Search(null, all, int.MaxValue).Count);
        Assert.Single(MetricCatalog.Search("cpu", all, -5));
        Assert.Empty(MetricCatalog.Search("cpu", null, 5));
        Assert.Empty(MetricCatalog.Search("cpu", [], 5));
        Assert.Single(MetricCatalog.Search("cpu", [null!, new MetricInfo { Id = "cpu.total", Name = null!, Keywords = null!, Group = null! }], 5));
        MetricCatalog.Search(new string('a', 1_000_000) + " \0 \ud800 ..:: %%", all, 5);
        MetricCatalog.Search(string.Join(' ', Enumerable.Repeat("cpu", 10_000)), all, 5);
    }

    [Fact]
    public void Search_does_not_change_what_it_is_given_and_gives_the_same_answer_twice()
    {
        var all = Everything();
        var before = all.Select(m => m.Id).ToList();
        var first = MetricCatalog.Search("mem", all, 20).Select(m => m.Id).ToList();
        var second = MetricCatalog.Search("mem", all, 20).Select(m => m.Id).ToList();
        Assert.Equal(first, second);
        Assert.Equal(before, all.Select(m => m.Id));
    }
}
