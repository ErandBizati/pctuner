using System.Text;
using System.Text.Json;
using PcTuner.Core;
using PcTuner.Core.Machine;

namespace PcTuner.Tests;

/// <summary>Which processor a name stands for, which die its threads are on, and which memory slots are filled.</summary>
public class ProcessorAndSlotTests
{
    private const long Gb = 1L << 30;

    [Theory]
    [InlineData("AMD Ryzen 7 3700X 8-Core Processor", "am4zen2")]
    [InlineData("AMD Ryzen 7 2700X Eight-Core Processor", "am4mono")]
    [InlineData("AMD Ryzen 5 2600E Six-Core Processor", "am4mono")]
    [InlineData("AMD Ryzen 5 3400G with Radeon Vega Graphics", "am4mono")]
    [InlineData("AMD Ryzen 7 5800X3D 8-Core Processor", "am4zen3")]
    [InlineData("AMD Ryzen 5 5600G with Radeon Graphics", "am4mono")]
    [InlineData("AMD Ryzen 5 5600GT with Radeon Graphics", "am4mono")]
    [InlineData("AMD Ryzen 5 5500", "am4mono")]
    [InlineData("AMD Ryzen 7 5700X 8-Core Processor", "am4zen3")]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", "am5")]
    [InlineData("AMD Ryzen 7 9800X3D 8-Core Processor", "am5")]
    [InlineData("AMD Ryzen 5 8600G w/ Radeon 760M Graphics", "am5mono")]
    [InlineData("AMD Ryzen 7 5800H with Radeon Graphics", "laptopamd")]
    [InlineData("AMD Ryzen 9 5900HX with Radeon Graphics", "laptopamd")]
    [InlineData("AMD Ryzen 9 7945HX with Radeon Graphics", "laptopamdchiplets")]
    [InlineData("AMD Ryzen AI 9 HX 370 w/ Radeon 890M", "laptopamd")]
    [InlineData("AMD Ryzen Threadripper 1950X 16-Core Processor", "tr4")]
    [InlineData("AMD Ryzen Threadripper 2990WX 32-Core Processor", "tr4")]
    [InlineData("AMD Ryzen Threadripper 3970X 32-Core Processor", "strx4")]
    [InlineData("AMD Ryzen Threadripper PRO 5975WX 32-Cores", "swrx8")]
    [InlineData("AMD Ryzen Threadripper 7980X 64-Cores", "str5")]
    [InlineData("AMD EPYC 7313P 16-Core Processor", "epyc")]
    [InlineData("AMD FX(tm)-8350 Eight-Core Processor", "am3")]
    [InlineData("AMD Phenom(tm) II X4 965 Processor", "am3")]
    [InlineData("Intel(R) Core(TM)2 Quad CPU    Q6600  @ 2.40GHz", "lga775")]
    [InlineData("Intel(R) Core(TM) i7 CPU         920  @ 2.67GHz", "lga1366")]
    [InlineData("Intel(R) Core(TM) i5 CPU         750  @ 2.67GHz", "lga1156")]
    [InlineData("Intel(R) Core(TM) i7 CPU       Q 720  @ 1.60GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM) i5-2500K CPU @ 3.30GHz", "lga1155")]
    [InlineData("Intel(R) Core(TM) i7-3770K CPU @ 3.50GHz", "lga1155")]
    [InlineData("Intel(R) Core(TM) i7-4790K CPU @ 4.00GHz", "lga1150")]
    [InlineData("Intel(R) Core(TM) i7-4710HQ CPU @ 2.50GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM) i7-5820K CPU @ 3.30GHz", "lga2011")]
    [InlineData("Intel(R) Core(TM) i7-7700K CPU @ 4.20GHz", "lga1151")]
    [InlineData("Intel(R) Core(TM) i9-9900K CPU @ 3.60GHz", "lga1151")]
    [InlineData("Intel(R) Core(TM) i9-10980XE CPU @ 3.00GHz", "lga2066")]
    [InlineData("Intel(R) Core(TM) i5-10400F CPU @ 2.90GHz", "lga1200")]
    [InlineData("11th Gen Intel(R) Core(TM) i7-11700K @ 3.60GHz", "lga1200")]
    [InlineData("11th Gen Intel(R) Core(TM) i5-1135G7 @ 2.40GHz", "laptopintel")]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400F", "lga1700")]
    [InlineData("12th Gen Intel(R) Core(TM) i7-1260P", "laptopintel")]
    [InlineData("13th Gen Intel(R) Core(TM) i9-13980HX", "laptopintel")]
    [InlineData("Intel(R) Core(TM) i9-14900K", "lga1700")]
    [InlineData("Intel(R) Core(TM) Ultra 9 285K", "lga1851")]
    [InlineData("Intel(R) Core(TM) Ultra 9 285H", "laptoptiles")]
    [InlineData("Intel(R) Core(TM) Ultra 7 155H", "laptoptiles")]
    [InlineData("Intel(R) Pentium(R) Gold G6400 CPU @ 4.00GHz", "lga1200")]
    [InlineData("Intel(R) Pentium(R) CPU G4560 @ 3.50GHz", "lga1151")]
    [InlineData("Intel(R) N100", "laptopintel")]
    [InlineData("Intel(R) Xeon(R) CPU E5-2680 v4 @ 2.40GHz", "lga2011")]
    [InlineData("Snapdragon(R) X Elite - X1E78100 - Qualcomm(R) Oryon(TM) CPU", "laptoparm")]
    [InlineData("AMD Ryzen 9 7940HX with Radeon Graphics", "laptopamdchiplets")]
    [InlineData("AMD Ryzen 7 7735HX with Radeon Graphics", "laptopamd")]
    [InlineData("AMD Ryzen 7 250 w/ Radeon 780M Graphics", "laptopamd")]
    [InlineData("AMD RYZEN AI MAX+ 395 w/ Radeon 8060S", "laptopamdchiplets")]
    [InlineData("AMD Athlon Gold 3150G with Radeon Graphics", "am4mono")]
    [InlineData("AMD Athlon Gold 3150U with Radeon Graphics", "laptopamd")]
    [InlineData("AMD FX-8800P Radeon R7, 12 Compute Cores 4C+8G", "laptopamd")]
    [InlineData("AMD A4-5000 APU with Radeon(TM) HD Graphics", "laptopamd")]
    [InlineData("AMD A10-7850K Radeon R7, 12 Compute Cores 4C+8G", "am3")]
    [InlineData("AMD EPYC 7551P 32-Core Processor", "epyc1")]
    [InlineData("AMD EPYC 7502P 32-Core Processor", "epyc2")]
    [InlineData("AMD EPYC 9654 96-Core Processor", "epyc")]
    [InlineData("Intel(R) Xeon(R) E-2436", "lga1700")]
    [InlineData("Intel(R) Xeon(R) CPU E3-1231 v3 @ 3.40GHz", "lga1150")]
    [InlineData("Intel(R) Xeon(R) CPU X3470 @ 2.93GHz", "lga1156")]
    [InlineData("Intel(R) Xeon(R) CPU X5670 @ 2.93GHz", "lga1366")]
    [InlineData("Intel(R) Xeon(R) W-11955M CPU @ 2.60GHz", "laptopintel")]
    [InlineData("Intel(R) Xeon(R) CPU D-1541 @ 2.10GHz", "laptopintel")]
    [InlineData("Intel(R) Xeon(R) Gold 6148 CPU @ 2.40GHz", "xeon")]
    [InlineData("Intel(R) Core(TM) i7 CPU       X 980  @ 3.33GHz", "lga1366")]
    [InlineData("Intel(R) Core(TM) i7 CPU       X 920  @ 2.00GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM) i7 CPU       K 875  @ 2.93GHz", "lga1156")]
    [InlineData("Intel(R) Core(TM) i5-7Y54 CPU @ 1.20GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM) i7-8809G CPU @ 3.10GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM)2 Duo CPU     U9400  @ 1.40GHz", "laptopintel")]
    [InlineData("Intel(R) Core(TM)2 Duo CPU     SU9400 @ 1.40GHz", "laptopintel")]
    [InlineData("Intel(R) Xeon(R) Platinum 8280M CPU @ 2.70GHz", "xeon")]
    [InlineData("Intel(R) Xeon(R) CPU E3-1505M v5 @ 2.80GHz", "laptopintel")]
    [InlineData("Intel(R) Xeon(R) CPU           X5460  @ 3.16GHz", "lga775")]
    [InlineData("Intel(R) Xeon(R) CPU           E5520  @ 2.27GHz", "lga1366")]
    [InlineData("Demo CPU 8-Core", "processor")]
    [InlineData("", "processor")]
    public void A_name_finds_the_processor_it_stands_for(string name, string id) => Assert.Equal(id, ProcessorCatalogue.Find(name).Id);

    [Theory]
    [InlineData("AMD Ryzen 7 3700X 8-Core Processor", "AMD", "Ryzen 7 3700X")]
    [InlineData("12th Gen Intel(R) Core(TM) i5-12400F", "Intel", "Core i5-12400F")]
    [InlineData("Intel(R) Core(TM) i7 CPU         920  @ 2.67GHz", "Intel", "Core i7 920")]
    [InlineData("AMD Ryzen 7 7840HS w/ Radeon 780M Graphics", "AMD", "Ryzen 7 7840HS")]
    [InlineData("AMD FX(tm)-8350 Eight-Core Processor", "AMD", "FX-8350")]
    [InlineData("Demo CPU 8-Core", "", "Demo")]
    public void The_lid_has_the_maker_and_the_model_without_the_filler(string name, string maker, string model) =>
        Assert.Equal((maker, model), ProcessorCatalogue.Lettering(name));

    [Theory]
    [InlineData("AMD Ryzen 7 3700X 8-Core Processor", "4x2,4x2", 1)]             // two clusters on one die
    [InlineData("AMD Ryzen 3 3300X 4-Core Processor", "4x2", 1)]                 // one cluster is still a die
    [InlineData("AMD Ryzen 9 3950X 16-Core Processor", "4x2,4x2,4x2,4x2", 2)]
    [InlineData("AMD Ryzen 9 7950X 16-Core Processor", "8x2,8x2", 2)]
    [InlineData("AMD Ryzen 7 7800X3D 8-Core Processor", "8x2", 1)]
    [InlineData("AMD Ryzen Threadripper 1950X 16-Core Processor", "4x2,4x2,4x2,4x2", 2)]
    [InlineData("AMD Ryzen Threadripper 3970X 32-Core Processor", "4x2,4x2,4x2,4x2,4x2,4x2,4x2,4x2", 4)]
    [InlineData("AMD EPYC 7502P 32-Core Processor", "4x2,4x2,4x2,4x2,4x2,4x2,4x2,4x2", 4)]
    [InlineData("Intel(R) Core(TM) i9-14900K", "8x2+16", 1)]
    public void Dies_are_counted_from_the_caches_Windows_lists(string name, string layout, int dies)
    {
        var threads = ThreadPlace.Parse(layout);
        var (places, count) = new Processor(name, ProcessorCatalogue.Find(name), threads).Dies(threads.Count);

        Assert.Equal(dies, count);
        Assert.Equal(threads.Count, places.Count);
        Assert.Equal(dies, places.Select(p => p.Group).Distinct().Count());
    }

    [Fact]
    public void Without_a_list_from_Windows_the_dies_are_guessed_for_every_thread()
    {
        var (places, dies) = new Processor("", ProcessorCatalogue.Get("am5")!, []).Dies(32);
        Assert.Equal((32, 2), (places.Count, dies));
        // A list for another number of threads is of no use either.
        Assert.Equal(16, new Processor("", ProcessorCatalogue.Unknown, ThreadPlace.Parse("2x2")).Dies(16).Places.Count);
        Assert.Empty(new Processor("", ProcessorCatalogue.Get("am5")!, []).Dies(0).Places);
    }

    [Fact]
    public void Threads_are_placed_by_the_numbers_Windows_gives_them()
    {
        // Two capable cores of two threads, then two lesser ones; the last is outside the shared cache.
        var places = ThreadPlace.From([(0b000011, 1), (0b001100, 1), (0b010000, 0), (0b100000, 0)], [0b011111]);
        Assert.Equal([new(0, 0, 1), new(0, 0, 1), new(1, 0, 1), new(1, 0, 1), new(2, 0, 0), new(3, 1, 0)], places);
        Assert.Empty(ThreadPlace.From([(0b0001, 0), (0b0100, 0)], [])); // a gap: the list could not be read by number
        Assert.Empty(ThreadPlace.From([], []));
    }

    [Fact]
    public void Every_model_has_a_size_and_a_name_of_its_own()
    {
        Assert.Equal(ProcessorCatalogue.All.Count, ProcessorCatalogue.All.Select(m => m.Id).Distinct().Count());
        Assert.All(ProcessorCatalogue.All, m => Assert.True(m.Width is > 20 and < 80 && m.Depth is > 20 and < 80 && m.Groups > 0));
        Assert.All(ProcessorCatalogue.All.Where(m => m.Lid == LidShape.Bare), m => Assert.Equal(Contacts.Balls, m.Contacts));
    }

    // --- memory slots ---

    [Fact]
    public void Two_sticks_stay_in_the_slots_the_firmware_says_they_are_in()
    {
        // As a real Ryzen board with two sticks lists them.
        var slots = SmbiosMemory.Outwards(SmbiosMemory.ParseSlots(Table(
            Slot(0, 0x02, 0x02, "DIMM 0", "P0 CHANNEL A"), Slot(16384, 0x1A, 0x09, "DIMM 1", "P0 CHANNEL A"),
            Slot(0, 0x02, 0x02, "DIMM 0", "P0 CHANNEL B"), Slot(16384, 0x1A, 0x09, "DIMM 1", "P0 CHANNEL B"))));

        Assert.Equal([0, 16 * Gb, 0, 16 * Gb], slots.Select(s => s.SizeBytes));
        Assert.Equal(["", "DIMM", "", "DIMM"], slots.Select(s => s.Form));
    }

    [Theory]
    [InlineData("DIMM_B2,DIMM_B1,DIMM_A2,DIMM_A1", "DIMM_A1,DIMM_A2,DIMM_B1,DIMM_B2")]
    [InlineData("ChannelB-DIMM0,ChannelA-DIMM1,ChannelA-DIMM0", "ChannelA-DIMM0,ChannelA-DIMM1,ChannelB-DIMM0")]
    [InlineData("Controller1-ChannelA-DIMM0,Controller0-ChannelB-DIMM0,Controller0-ChannelA-DIMM0", "Controller0-ChannelA-DIMM0,Controller0-ChannelB-DIMM0,Controller1-ChannelA-DIMM0")]
    [InlineData("P0 CHANNEL B DIMM 1,P0 CHANNEL A DIMM 0", "P0 CHANNEL A DIMM 0,P0 CHANNEL B DIMM 1")]
    [InlineData("DIMM 1,DIMM 0", "DIMM 1,DIMM 0")]                         // no channel: the firmware's order stands
    [InlineData("DIMM_B1,Slot 2,DIMM_A1", "DIMM_B1,Slot 2,DIMM_A1")]       // one that says nothing: the same
    [InlineData("DIMM_B1,DIMM_A1,DIMM_A1", "DIMM_B1,DIMM_A1,DIMM_A1")]     // two that say the same: the same
    public void Slots_are_put_in_order_by_name_only_when_every_name_says_where_it_is(string listed, string ordered) =>
        Assert.Equal(ordered, string.Join(",", SmbiosMemory.Outwards([.. listed.Split(',').Select(n => new MemoryModule(n, 0, 0, 0, ""))]).Select(m => m.Slot)));

    [Fact]
    public void Forms_are_told_apart_and_memory_that_is_not_the_main_one_is_left_out()
    {
        byte[] flash = [16, 0x0F, 0x50, 0, 3, 5, 3, 0, 0, 0, 0, 0xFE, 0xFF, 1, 0, 0, 0]; // an array used as flash
        var slots = SmbiosMemory.ParseSlots(Table(flash,
            Slot(16, 0x09, 0x05, "Flash", "ROM", array: 0x50), Slot(8192, 0x22, 0x0D, "DIMM 0", "A"), Slot(4096, 0x23, 0x0B, "DIMM 1", "B")));
        Assert.Equal([("SODIMM", "DDR5"), ("Soldered", "LPDDR5")], slots.Select(s => (s.Form, s.Type)));
    }

    [Theory]
    [InlineData("8,8,8,8", "DIMM", "4 × 8 GB", "all 4 slots")]
    [InlineData("0,16,0,16", "DIMM", "2 × 16 GB", "slots 2 and 4 of 4")]
    [InlineData("0,16,0,0", "DIMM", "1 × 16 GB", "slot 2 of 4")]
    [InlineData("8,16,8,0", "DIMM", "2 × 8 GB + 1 × 16 GB", "slots 1, 2 and 3 of 4")]
    [InlineData("16,16", "SODIMM", "2 × 16 GB", "both slots")]
    [InlineData("4,4,4,4", "Soldered", "4 × 4 GB", "soldered")]
    [InlineData("8,16", "Soldered,SODIMM", "1 × 8 GB soldered + 1 × 16 GB", "the only slot")]
    [InlineData("16,8", "SODIMM,Soldered", "1 × 8 GB soldered + 1 × 16 GB", "the only slot")]
    [InlineData("8,0", "Soldered,", "1 × 8 GB soldered", "1 free slot")]
    [InlineData("0,0", "", "", "")]
    public void What_is_fitted_is_said_in_words(string gigabytes, string forms, string sizes, string places) =>
        Assert.Equal((sizes, places), MemorySlot.Describe([.. gigabytes.Split(',').Select((s, i) =>
            new MemorySlot { SizeBytes = int.Parse(s) * Gb, Form = forms.Contains(',') ? forms.Split(',')[i] : forms })]));

    [Fact]
    public void Slots_reach_the_dashboard_and_an_older_collector_sends_none()
    {
        var info = new MachineInfo { MemoryModules = 1, MemorySlots = 2, Slots = [new MemorySlot { Name = "A1" }, new MemorySlot { Name = "A2", SizeBytes = 8 * Gb, Type = "DDR4", Form = "DIMM" }] };
        var back = JsonSerializer.Deserialize<Snapshot>(JsonSerializer.Serialize(new Snapshot { Machine = info }, SnapshotJson.Options), SnapshotJson.Options)!.Machine!;
        Assert.Equal(info.Slots.Select(s => (s.Name, s.SizeBytes, s.Type, s.Form)), back.Slots.Select(s => (s.Name, s.SizeBytes, s.Type, s.Form)));
        Assert.Empty(JsonSerializer.Deserialize<MachineInfo>("{}", SnapshotJson.Options)!.Slots);
    }

    [Theory]
    [InlineData(1, 1)] // "other": firmware that does not know is believed, as it was before
    [InlineData(3, 1)]
    [InlineData(5, 0)] // flash
    public void Only_memory_that_says_it_is_something_else_is_left_out(byte use, int slots) =>
        Assert.Equal(slots, SmbiosMemory.ParseSlots(Table([16, 0x0F, 0x10, 0, 3, use, 3, 0, 0, 0, 0, 0xFE, 0xFF, 1, 0, 0, 0], Slot(8192, 0x1A, 0x09, "DIMM 0", "A"))).Count);

    private static byte[] Table(params byte[][] records)
    {
        byte[] body = [.. records.SelectMany(r => r), 127, 4, 0, 0, 0, 0];
        return [0, 3, 3, 0, .. BitConverter.GetBytes(body.Length), .. body];
    }

    private static byte[] Slot(int megabytes, byte type, byte form, string locator, string bank, ushort array = 0x10)
    {
        byte[] record = new byte[0x28];
        (record[0], record[1], record[0x0E], record[0x10], record[0x11], record[0x12]) = (17, 0x28, form, 1, 2, type);
        BitConverter.GetBytes(array).CopyTo(record, 4);
        BitConverter.GetBytes((ushort)megabytes).CopyTo(record, 0x0C);
        return [.. record, .. Encoding.ASCII.GetBytes(locator), 0, .. Encoding.ASCII.GetBytes(bank), 0, 0];
    }
}
