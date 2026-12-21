using PcTuner.Core.Machine;

namespace PcTuner.Tests;

public class GraphicsCardTests
{
    private const string Evga = @"PCI\VEN_10DE&DEV_1E84&SUBSYS_32773842&REV_A1";

    [Theory]
    [InlineData("NVIDIA GeForce RTX 2070 SUPER", "2070super")]
    [InlineData("NVIDIA GeForce RTX 3080", "3080")]
    [InlineData("NVIDIA GeForce RTX 3080 Ti", "3080ti")]
    [InlineData("NVIDIA GeForce RTX 4070 Ti SUPER", "4070tisuper")]
    [InlineData("NVIDIA GeForce RTX 4090 D", "4090")]
    [InlineData("NVIDIA GeForce RTX 5060 Ti", "5060ti")]
    [InlineData("NVIDIA GeForce GTX 1060 6GB", "1060")]
    [InlineData("NVIDIA GeForce GTX 1060 3GB", "1060")]
    [InlineData("NVIDIA GeForce GTX 650 Ti BOOST", "650tiboost")]
    [InlineData("NVIDIA GeForce GTX 1660 SUPER", "1660super")]
    [InlineData("NVIDIA GeForce GT 1030", "1030")]
    [InlineData("NVIDIA GeForce GT 730", "710")]
    [InlineData("NVIDIA GeForce GTX 745", "750")]
    [InlineData("NVIDIA GeForce GTX 580", "680")]
    [InlineData("NVIDIA GeForce GTX 560 Ti", "660ti")]
    [InlineData("NVIDIA GeForce GTX TITAN", "titan")]
    [InlineData("NVIDIA GeForce GTX TITAN Black", "titanblack")]
    [InlineData("NVIDIA GeForce GTX TITAN Z", "titanz")]
    [InlineData("NVIDIA GeForce GTX TITAN X", "titanxm")]
    [InlineData("NVIDIA TITAN X (Pascal)", "titanx")]
    [InlineData("NVIDIA TITAN Xp", "titanxp")]
    [InlineData("NVIDIA TITAN RTX", "titanrtx")]
    [InlineData("NVIDIA GeForce RTX 6090", "5090")]
    [InlineData("NVIDIA RTX A4000", "workstation")]
    [InlineData("NVIDIA RTX 4000 Ada Generation", "workstation")]
    [InlineData("NVIDIA RTX PRO 6000 Blackwell Workstation Edition", "workstation")]
    [InlineData("Quadro P2000", "workstation")]
    [InlineData("NVIDIA GeForce RTX 4080 Laptop GPU", "laptop")]
    [InlineData("NVIDIA GeForce RTX 2070 with Max-Q Design", "laptop")]
    [InlineData("NVIDIA GeForce GTX 970M", "laptop")]
    [InlineData("NVIDIA GeForce MX450", "laptop")]
    [InlineData("AMD Radeon RX 6800M", "laptop")]
    [InlineData("AMD Radeon RX 7600S", "laptop")]
    [InlineData("Intel(R) Arc(TM) A370M Graphics", "laptop")]
    [InlineData("AMD Radeon HD 7900 Series", "hd7000")]
    [InlineData("AMD Radeon R9 200 Series", "r9200")]
    [InlineData("AMD Radeon R9 390 Series", "r9300")]
    [InlineData("AMD Radeon (TM) R9 Fury Series", "r9300")]
    [InlineData("Radeon RX 580 Series", "rx400")]
    [InlineData("Radeon RX 560 Series", "rx400")]
    [InlineData("Radeon RX Vega", "vega")]
    [InlineData("AMD Radeon VII", "vega")]
    [InlineData("AMD Radeon RX 5700 XT", "rx5000")]
    [InlineData("AMD Radeon RX 6600", "rx6000")]
    [InlineData("AMD Radeon RX 7900 XTX", "rx7000")]
    [InlineData("AMD Radeon RX 9070 XT", "rx9000")]
    [InlineData("AMD Radeon(TM) Graphics", "integrated")]
    [InlineData("AMD Radeon 780M Graphics", "integrated")]
    [InlineData("AMD Radeon(TM) Vega 8 Graphics", "integrated")]
    [InlineData("Intel(R) UHD Graphics 770", "integrated")]
    [InlineData("Intel(R) Iris(R) Xe Graphics", "integrated")]
    [InlineData("Intel(R) Arc(TM) Graphics", "integrated")]
    [InlineData("Intel(R) Arc(TM) 140V GPU (16GB)", "integrated")]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", "arc")]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", "arc")]
    [InlineData("Intel(R) Graphics", "integrated")]
    [InlineData("Radeon (TM) RX 480 Graphics", "rx400")]
    [InlineData("Radeon RX 580 Graphics", "rx400")]
    [InlineData("AMD Radeon(TM) RX Vega 11 Graphics", "integrated")]
    [InlineData("AMD Radeon(TM) R5 Graphics", "integrated")]
    [InlineData("AMD Radeon(TM) R7 Graphics", "integrated")]
    [InlineData("AMD Radeon(TM) 8060S Graphics", "integrated")]
    [InlineData("Intel(R) Arc(TM) B390 GPU", "integrated")]
    [InlineData("AMD Radeon(TM) HD 8610G", "integrated")]
    [InlineData("NVIDIA GeForce 940MX", "laptop")]
    [InlineData("NVIDIA GeForce 840M", "laptop")]
    [InlineData("NVIDIA GeForce 610M", "laptop")]
    [InlineData("AMD Radeon R5 M330", "laptop")]
    [InlineData("AMD Radeon HD 7700M Series", "laptop")]
    [InlineData("AMD Radeon HD 8750M", "laptop")]
    [InlineData("AMD Radeon something", "card")]
    [InlineData("NVIDIA GeForce 9800 GT", "card")]
    [InlineData("NVIDIA GeForce 8800 GTX", "card")]
    [InlineData("Something new", "card")]
    [InlineData("Microsoft Basic Display Adapter", "card")]
    [InlineData("", "card")]
    public void A_driver_s_name_leads_to_its_model(string name, string model) => Assert.Equal(model, GraphicsCards.Describe(name, Evga).Model.Id);

    [Fact]
    public void Every_geforce_in_the_catalogue_is_found_by_its_own_name()
    {
        var geforce = CardCatalogue.All.Where(m => char.IsDigit(m.Id[0])).ToList();
        Assert.True(geforce.Count > 55);
        foreach (var model in geforce)
        {
            string kind = model.Name.StartsWith("GT ") ? "" : model.Series.StartsWith("RTX") ? "RTX " : "GTX ";
            Assert.Equal(model, CardCatalogue.Find("NVIDIA GeForce " + kind + model.Name));
        }
    }

    [Fact]
    public void Every_model_can_be_drawn()
    {
        Assert.Equal(CardCatalogue.All.Count, CardCatalogue.All.Select(m => m.Id).Distinct().Count());
        foreach (var model in CardCatalogue.All.Where(m => m.Design is not CardDesign.Integrated))
        {
            Assert.InRange(model.Length, 130, 330);
            Assert.InRange(model.Slots, 1, 3);
            Assert.InRange(model.Chips, 1, 24);
            Assert.InRange(model.Fans, 1, 3);
            Assert.True(model.Board <= model.Length);
            Assert.All(model.Power, pins => Assert.Contains(pins, new[] { 6, 8, 12, 16 }));
        }
    }

    [Fact]
    public void Other_fans_leave_the_rest_of_the_card_and_never_make_one_where_there_is_none()
    {
        var card = CardCatalogue.Get("2070super")!;
        var other = CardCatalogue.WithFans(card, 3);
        Assert.Equal((3, CardDesign.Open, card.Chips, card.Series), (other.Fans, other.Design, other.Chips, other.Series));
        Assert.Equal(card.Power, other.Power);
        Assert.True(other.Length > card.Length);
        Assert.Same(CardCatalogue.Integrated, CardCatalogue.WithFans(CardCatalogue.Integrated, 2));
        Assert.Same(CardCatalogue.Laptop, CardCatalogue.WithFans(CardCatalogue.Laptop, 2));
    }

    [Fact]
    public void Picking_a_series_starts_at_the_same_place_in_it()
    {
        Assert.Equal("3070", CardCatalogue.In("RTX 30", CardCatalogue.Get("2070super")!).Id);
        foreach (string series in CardCatalogue.Series) Assert.Equal(series, CardCatalogue.In(series, CardCatalogue.Unknown).Series);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 2070 SUPER", "RTX 2070 SUPER")]
    [InlineData("NVIDIA GeForce GTX 1060 6GB", "GTX 1060 6GB")]
    [InlineData("NVIDIA GeForce RTX 4080 Laptop GPU", "RTX 4080")]
    [InlineData("NVIDIA TITAN RTX", "TITAN RTX")]
    [InlineData("AMD Radeon RX 7900 XTX", "RX 7900 XTX")]
    [InlineData("AMD Radeon(TM) Graphics", "Radeon Graphics")]
    [InlineData("Intel(R) Arc(TM) B580 Graphics", "Arc B580")]
    [InlineData("Intel(R) UHD Graphics 770", "UHD Graphics 770")]
    [InlineData("", "")]
    public void The_drawing_gives_a_card_the_name_people_use(string name, string shown) => Assert.Equal(shown, PcTuner.App.Scene.MachineScene.ShortName(name));

    [Fact]
    public void Choices_a_build_does_not_know_fall_back_and_leave_the_others()
    {
        var kept = new PcTuner.App.CockpitSettings { Card = "pushPull", CardCooler = "seven", Cooler = "aio360", Theme = "carbon" }.Checked();
        Assert.Equal(("detected", "reference", "aio360", "carbon"), (kept.Card, kept.CardCooler, kept.Cooler, kept.Theme));
        Assert.Equal("1080ti", new PcTuner.App.CockpitSettings { Card = "1080ti" }.Checked().Card);
    }

    [Theory]
    [InlineData("NVIDIA GeForce RTX 2070 SUPER", true)]
    [InlineData("NVIDIA GeForce GTX TITAN X", true)]
    [InlineData("NVIDIA GeForce GTX 580", false)]
    [InlineData("NVIDIA GeForce GT 730", false)]
    [InlineData("AMD Radeon R9 390 Series", false)]
    public void A_stand_in_is_not_called_the_card_itself(string name, bool exact)
    {
        CardCatalogue.Find(name, out bool found);
        Assert.Equal(exact, found);
    }

    [Fact]
    public void A_series_with_no_order_starts_with_the_ordinary_card() =>
        Assert.Same(CardCatalogue.Unknown, CardCatalogue.In("Other", CardCatalogue.Get("2070super")!));

    [Fact]
    public void A_saved_view_keeps_any_zoom_the_wheel_reaches() =>
        Assert.Equal(3.5, new PcTuner.App.CockpitSettings { HomeZoom = 3.5 }.Checked().HomeZoom);

    [Fact]
    public void The_maker_is_the_second_half_of_the_subsystem()
    {
        var card = GraphicsCards.Describe("NVIDIA GeForce RTX 2070 SUPER", Evga);
        Assert.Equal("EVGA", card.Maker);
        Assert.Equal("", GraphicsCards.Describe("Any", @"PCI\VEN_10DE&DEV_1E84").Maker);
        Assert.Equal("", GraphicsCards.Describe("Any", @"PCI\VEN_10DE&DEV_1E84&SUBSYS_3277ABCD").Maker);
    }

    [Fact]
    public void Each_adapter_is_listed_once_and_one_that_is_not_hardware_not_at_all()
    {
        var cards = GraphicsCards.From([
            ("Intel(R) UHD Graphics 770", @"PCI\VEN_8086&DEV_4680&SUBSYS_86941043&REV_0C"),
            ("NVIDIA GeForce RTX 2070 SUPER", Evga), ("NVIDIA GeForce RTX 2070 SUPER", Evga),
            ("Virtual display", @"ROOT\DISPLAY\0000"), ("", ""),
        ]);
        // A card known by name before one that is not, whichever comes first.
        Assert.Equal("2070super", GraphicsCards.From([("New adapter", @"PCI\VEN_8086&DEV_0001"), ("NVIDIA GeForce RTX 2070 SUPER", Evga)])[0].Model.Id);
        // The card before the processor's own graphics, whichever Windows lists first.
        Assert.Equal(["NVIDIA GeForce RTX 2070 SUPER", "Intel UHD Graphics 770"], cards.Select(c => c.Name));
    }

    [Fact]
    public void Reading_this_pc_does_not_fail() => Assert.NotNull(GraphicsCards.Read());
}
