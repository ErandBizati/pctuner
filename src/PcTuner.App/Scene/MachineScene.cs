using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using PcTuner.Core;
using PcTuner.Core.Hold;
using PcTuner.Core.Machine;

namespace PcTuner.App.Scene;

/// <summary>One program on the rail, as the list beside the drawing shows it.</summary>
public sealed record Wired(string Name, Color Color, double CpuPercent, double GpuPercent, long PrivateBytes, bool Primary, bool OnRecord, bool Held, bool Watched);

/// <summary>
/// The whole PC as an exploded technical drawing: real parts pulled apart along their centre lines, every
/// moving or coloured thing on them a reading.
///
/// - The processor: a tile on the chip for each thread, as tall and as hot in colour as that thread is busy.
///   The cooler's fan turns as fast as the processor is busy (its real speed is not something Windows gives).
/// - The graphics card: the chip takes the colour of its load, the memory chips round it light up as video
///   memory fills, the fins take the colour of its temperature, and the fans turn at the speed the driver
///   reports. When it reports none they stand still.
/// - The memory sticks, as many as are fitted: their chips light up as RAM fills, one stick after another.
///   The scale beside their slots is commit against its limit.
/// - The drives, each drawn as what it is (hard disk, SSD, M.2) when that is known: the scale along its side
///   is how busy it is, and a hard disk's platter turns with it.
/// - The network: a plug and two wires, marks running in as fast as data arrives and out as fast as it is sent.
/// - The programs: blocks on a rail, as tall as the memory they hold, each wired to the part it leans on
///   most, with marks running along the wire as fast as it uses the processor. A program on hold is lifted
///   off its socket and its wire is dead.
///
/// The lines a part is drawn with turn amber or red while a warning is about that part.
/// Everything can be pointed at: hovering or clicking reports the metric or program under the pointer.
/// </summary>
public sealed partial class MachineScene : Stage
{
    private const int MaxPrograms = 12, MaxDisks = 6, MaxSticks = 8;
    private const double ChipX = -1.6, ChipZ = -1.5;      // the middle of the processor
    private const double TileFloor = 0.30, TileHeight = 0.85;
    private const double RailX = -8.3, RailZ = -2.4, RailPitch = 0.66;
    private const double CableEnd = -7.9, CableFrom = -5.8, PacketGap = 0.5;

    /// <summary>The view the drawing is composed for.</summary>
    public const double SetYaw = -35, SetPitch = 30;

    private static readonly MeshGeometry3D Nothing = new();

    // --- things that move ---

    private sealed class Eased(double value)
    {
        public double Now = value, Want = value;
        public bool Step(double k, bool snap)
        {
            if (snap || Math.Abs(Want - Now) < 1e-4) { bool moved = Now != Want; Now = Want; return moved; }
            Now += (Want - Now) * k;
            return true;
        }
    }

    /// <summary>A row of small solids lit one after another. Two models whatever the count: the lit ones and the rest.</summary>
    private sealed class Cells
    {
        public required Action<Draft, Material, int> Draw;
        public required int Count;
        public required GeometryModel3D Lit, Unlit;
        public readonly Eased Value = new(0);
        private int _lit = -1;

        public void Step(double k, bool snap)
        {
            if (!Value.Step(k, snap) && _lit >= 0) return;
            // Any use at all lights the first one, so "a little" never looks like "nothing".
            int lit = Value.Now <= 0.004 ? 0 : Math.Clamp((int)Math.Ceiling(Value.Now * Count - 1e-6), 1, Count);
            if (lit == _lit) return;
            _lit = lit;
            Lit.Geometry = Some(0, lit);
            Unlit.Geometry = Some(lit, Count);
        }

        private MeshGeometry3D? Some(int from, int to)
        {
            var draft = new Draft();
            for (int i = from; i < to; i++) Draw(draft, Look.Empty, i); // only the shape is used; the model has the colour
            return draft.Solid;
        }
    }

    private sealed class Tile
    {
        public required GeometryModel3D Model;
        public required ScaleTransform3D Height;
        public required Rect Foot;
        public readonly Eased Load = new(0);
    }

    private sealed class Disk
    {
        public required Cells Busy;
        public required Callout Label;
        public required TextBlock Text;
        public required AxisAngleRotation3D Platter;
        public readonly List<Part> Parts = [];
    }

    /// <summary>The part a program uses most of.</summary>
    private enum Leans { Nothing, Processor, Graphics, Memory }

    private sealed class Program
    {
        public required int Slot;
        public required GeometryModel3D Block, Edges, Wire;
        public required TranslateTransform3D Lift;
        public required Callout Label;
        public required TextBlock Text;
        public string Name = "";
        public Color Color;
        public bool Held;
        public Leans On, Maybe;
        public int MaybeFor;
        public Point3D[] Route = [];
        public double Length, Travel, Speed;
        public readonly Eased Height = new(0), Raised = new(0), Drawn = new(0);
    }

    private readonly GraphicsCard _cardMade;
    private readonly bool _painted;
    private readonly Part _package, _lid, _cooler, _coolerFan, _cardBoard, _cardBack, _shroud, _plug;
    private readonly Part? _radiator;
    private readonly List<GeometryModel3D> _cpuRings = [], _gpuRings = [];
    private GeometryModel3D? _hoses, _pumpFace, _cardGlow;
    private (Point3D Pump, Point3D Radiator)[] _hoseEnds = [];
    private double _hosesAt = -1;
    private string _pumpText = "";
    private readonly List<Part> _memory = [];
    private readonly List<Cells> _stickCells = [];
    private readonly List<Tile> _tiles = [];
    private readonly List<Disk> _disks = [];
    private readonly Program[] _programs = new Program[MaxPrograms];
    private readonly GeometryModel3D _tileEdges, _cardChip, _fins, _sockets, _socketEdges, _marks;
    private readonly AxisAngleRotation3D _coolerTurn = new(new Vector3D(0, 1, 0), 0), _cardTurnA = new(new Vector3D(0, 1, 0), 0), _cardTurnB = new(new Vector3D(0, 1, 0), 0);
    private readonly TranslateTransform3D _in = new(), _out = new();
    private readonly Cells _cpuScale, _gpuScale, _vram, _commit;
    private readonly Eased _cpuLoad = new(0), _cardFan = new(0);
    private readonly TextBlock _cpuText, _gpuText, _vramText, _memoryText, _netText;
    private readonly Callout _memoryCallout, _programsCallout;
    private double _inSpeed, _outSpeed, _inTravel, _outTravel, _memoryUsed;
    private double _tilesOut = -1;
    private int _card;
    private string _cpuName = "", _gpuName = "", _diskShape = "";
    private GeometryModel3D? _cpuPrint;
    private string _cpuModel = "";
    private int _sticksRead = -1; // not heard yet; 0 when Windows does not say
    private string _slotsText = "";
    private Dictionary<int, string> _driveKinds = [];
    private Dictionary<char, Severity> _marked = [];
    private bool _started, _cardRead;

    /// <summary>The programs on the rail, in the order the list beside the drawing shows them.</summary>
    public IReadOnlyList<Wired> Programs { get; private set; } = [];

    /// <param name="options">How the user wants it drawn. A change of these is a new scene: see <see cref="TakeOver"/>.</param>
    /// <param name="card">The graphics card to draw, in the shape the user wants it in.</param>
    /// <param name="processor">The processor to draw, and which of its threads is where.</param>
    public MachineScene(CockpitSettings options, GraphicsCard card, Processor processor) : base(SetYaw, SetPitch, room: new Thickness(0.3, 0.3, 0.3, 0.3), options)
    {
        _reach = options.Spread switch { "tight" => 0.62, "wide" => 1.35, _ => 1 };
        _speed = options.FanSpeed switch { "slow" => 0.45, "fast" => 1.6, _ => 1 };
        _cardMade = card;
        _painted = options.CardColor.Length > 0;
        _cpu = processor;
        (_pw, _pd, _postX, _postZ) = Measure(processor.Model);
        BuildBoard();

        // Processor, from the board up. Orders run outwards: the fan leaves first and goes back last.
        _package = Pull(0, 0.95, 0, 1);
        _lid = Pull(0, 2.75, 0, 2);
        if (options.Cooler == "air")
        {
            _cooler = Pull(0, 4.1, 0, 3);
            _coolerFan = Pull(0, 4.8, 0, 4);
            AddCentreLine(_coolerFan, new Point3D(ChipX, 1.95, ChipZ));
        }
        else
        {
            _cooler = Pull(0, 3.9, 0, 3);
            // To the right as well as back: the list of programs covers the corner they would otherwise go to.
            _coolerFan = Pull(1.2, 1.1, 0.1, 3);
            _radiator = Pull(1.2, 1.1, -1.5, 4);
        }
        AddCentreLine(_lid, new Point3D(ChipX, 0.2, ChipZ));
        foreach (var (dx, dz) in Posts)
            AddCentreLine(_cooler, new Point3D(ChipX + dx, 0.05, ChipZ + dz));
        _cpuScale = BuildProcessor(out _tileEdges);

        // Graphics card: out of its slot, up a little and towards the viewer.
        bool slotted = card.Model.Design != CardDesign.Integrated;
        _cardBack = Pull(0.6, 0.35, 1.7, 2);
        _cardBoard = slotted ? Pull(0.6, 0.35, 3.4, 3) : Pull(0, 2.05, 0, 1);
        _shroud = Pull(0.6, 0.35, 6.3, 4);
        (_gpuScale, _vram, _cardChip, _fins) = BuildCard();
        if (slotted)
        {
            double near = _plan.Bracket ? -3.7 : _plan.Start + 0.2, far = _plan.End - 0.2;
            foreach (double x in (double[])[_plan.Bracket ? -3.0 : -1.5, 0.6]) AddCentreLine(_cardBoard, new Point3D(x, 0.3, 1.9), new Point3D(x, 0.65, 1.9));
            foreach (var (x, y) in ((double, double)[])[(near, 0.42), (far, 0.42), (near, 2.2), (far, 2.2)])
                AddCentreLine(_shroud, new Point3D(x, y, 2.0));
        }

        _commit = Scale(new Point3D(3.35, 0, -3.1), new Vector3D(0, 0, 1), 3.6, 30, Look.Memory, null, "mem.commit");

        _plug = Pull(-1.6, 0, 0, 1);
        AddCentreLine(_plug, new Point3D(-5.25, 0.5, -3.32));
        BuildNetwork();

        _sockets = Add(Nothing, Look.Slate, null);
        _socketEdges = Add(Nothing, Look.InkLight, null);
        for (int i = 0; i < MaxPrograms; i++) _programs[i] = AddProgram(i);
        _marks = Add(Nothing, Look.Bone, null);

        (_cpuText, _) = Describe("PROCESSOR", Look.Cpu, _package, new Point3D(ChipX - _pw, 0.24, ChipZ - 0.3), new Vector(-0.6, 0.95),
            home: new Vector(0.9, 4.0));
        if (slotted)
        {
            (_gpuText, _) = Describe("GRAPHICS", Look.Gpu, _shroud, new Point3D(_plan.End, 0.3, _plan.High), _plan.End < 2.2 ? new Vector(-0.05, -0.68) : new Vector(-0.05, -1.05), home: new Vector(1.0, -1.2));
            (_vramText, _) = Describe("VIDEO MEMORY", Look.Gpu, _cardBoard, new Point3D(-1.45, 0.6, 2.0), new Vector(-2.3, -1.7), home: new Vector(-0.1, -2.55));
        }
        else
        {
            (_gpuText, _) = Describe("GRAPHICS", Look.Gpu, _cardBoard, new Point3D(ChipX - 0.95, 0.12, ChipZ - 0.2), new Vector(-2.85, 0.005), home: new Vector(2.6, 3.6));
            // Its memory is the PC's own, which has its place in the drawing; there is nothing more to say here.
            (_vramText, var shared) = Describe("VIDEO MEMORY", Look.Gpu, _cardBoard, new Point3D(ChipX, 0.25, ChipZ), default);
            shared.Shown = false;
        }
        _gpuName = card.Name;
        (_memoryText, _memoryCallout) = Describe("MEMORY", Look.Memory, null, default, new Vector(0.45, 0.95));
        (_netText, _) = Describe("NETWORK", Look.NetDown, _plug, new Point3D(-5.6, 0.74, -3.32), new Vector(-0.1, 0.45));
        (var key, _programsCallout) = Describe("PROGRAMS", Look.Dim, null, default, new Vector(-0.35, -0.2));
        key.Text = "taller: more memory  ·  faster: more processor";
        key.FontSize = 12.5;
        _programsCallout.Key = true;
        BuildMemory(GuessSlots(2, 4)); // until the collector has said

        if (options.Programs) return;
        // The list beside the drawing still has them.
        _programsCallout.Shown = false;
        foreach (var model in _programs.SelectMany(p => (GeometryModel3D[])[p.Block, p.Edges, p.Wire]).Concat([_sockets, _socketEdges, _marks])) Show(model, false);
    }

    private readonly double _reach = 1, _speed = 1;

    /// <summary>A part pulled out by this much, as far apart as the user likes things.</summary>
    private Part Pull(double x, double y, double z, int order) => AddPart(new Vector3D(x, y, z) * _reach, order);

    /// <summary>Takes the place of another drawing of this machine, made for other options: the same view of the same readings.</summary>
    public void TakeOver(MachineScene other)
    {
        _started = other._started;
        _stayWith = other._card;
        Continue(other);
    }

    // --- data in ---

    public void Update(Snapshot s, IReadOnlySet<string> onRecord, IReadOnlyCollection<HoldRecord>? held = null, IReadOnlySet<string>? watched = null)
    {
        double cpu = Math.Clamp(s.Cpu.TotalPercent, 0, 100);
        ShowThreads(s.Cpu.CorePercent);
        _cpuLoad.Want = _cpuScale.Value.Want = cpu / 100;
        string cpuName = KeepProcessorName ? _cpu.Name : s.Cpu.Name;
        if (cpuName != _cpuName) PrintProcessor(_cpuName = cpuName);
        _cpuText.Text = _cpuModel + (s.Cpu.EffectiveMhz is { } mhz ? $"\n{cpu:0}%  ·  {mhz / 1000:0.0} GHz" : $"\n{cpu:0}%");
        ShowOnPump(cpu);

        ShowCard(s);

        _memoryUsed = s.Memory.TotalBytes > 0 ? Math.Clamp(1 - (double)s.Memory.AvailableBytes / s.Memory.TotalBytes, 0, 1) : 0;
        FillSticks();
        _commit.Value.Want = s.Memory.CommitLimitBytes > 0 ? Math.Clamp((double)s.Memory.CommitBytes / s.Memory.CommitLimitBytes, 0, 1) : 0;
        _memoryText.Text = $"{Gb(s.Memory.TotalBytes - s.Memory.AvailableBytes)} of {Gb(s.Memory.TotalBytes)} GB\ncommit {_commit.Value.Want * 100:0}%" + _sticksRead switch
        {
            0 => "\nsticks not read",
            _ => _slotsText.Length > 0 ? "\n" + _slotsText : "",
        };

        ShowDisks(s.Disks);

        // Speed grows with the logarithm of the rate, so a trickle is visible and a flood is not a blur.
        _inSpeed = FlowSpeed(s.Network.ReceiveBytesPerSec);
        _outSpeed = FlowSpeed(s.Network.SendBytesPerSec);
        _netText.Text = $"↓ {Rate(s.Network.ReceiveBytesPerSec)}\n↑ {Rate(s.Network.SendBytesPerSec)}";

        ShowPrograms(s, onRecord, held, watched);
        Mark(s.Findings);

        if (!_started)
        {
            // The first reading: the machine is shown whole, then comes apart.
            _started = true;
            Enter();
        }
        else Changed();
    }

    /// <summary>Takes the memory slots and the kinds of drives from what the collector read about the PC.</summary>
    public void Fit(MachineInfo machine)
    {
        _sticksRead = machine.MemoryModules;
        if (machine.MemoryModules > 0)
        {
            // A collector from before the slots were listed sends only how many there are.
            bool listed = machine.Slots.Count(s => s.SizeBytes > 0) == machine.MemoryModules;
            IReadOnlyList<MemorySlot> slots = listed ? machine.Slots : GuessSlots(machine.MemoryModules, Math.Max(machine.MemorySlots, machine.MemoryModules));
            var (sizes, places) = MemorySlot.Describe(slots);
            _slotsText = listed ? sizes + "\n" + places : "";
            // With more than there is room for, the empty ones are left out first.
            int empty = Math.Max(0, MaxSticks - slots.Count(s => s.SizeBytes > 0));
            var drawn = slots.Count <= MaxSticks ? slots : [.. slots.Where(s => s.SizeBytes > 0 || empty-- > 0).Take(MaxSticks)];
            static string Pattern(IEnumerable<MemorySlot> s) => string.Join("|", s.Select(m => $"{m.SizeBytes > 0}{m.Type}{m.Form}"));
            if (drawn.Count < slots.Count && sizes.Length > 0) _slotsText += $"\n{drawn.Count} of {slots.Count} slots drawn";
            if (Pattern(drawn) != Pattern(_slots)) BuildMemory(drawn);
        }
        var kinds = new Dictionary<int, string>();
        foreach (var drive in machine.Drives)
        {
            // The name starts "Disk 2"; the demo's is only the number.
            if (Number().Match(drive.Name) is { Success: true } number)
                kinds[int.Parse(number.Value)] = drive.Media == "HDD" ? "disk" : drive.Media != "SSD" ? "" : drive.Bus == "NVMe" ? "m2" : "ssd";
        }
        _driveKinds = kinds; // the drives are drawn again, if this changes any, with the next sample
    }

    /// <summary>Slots with sticks where they usually go when nothing says which are filled: in every other one, starting with the second.</summary>
    private static List<MemorySlot> GuessSlots(int sticks, int slots) =>
        [.. Enumerable.Range(0, slots).Select(i => new MemorySlot { SizeBytes = (sticks * 2 <= slots ? i % 2 == 1 && i / 2 < sticks : i < sticks) ? 1 : 0 })];

    [GeneratedRegex(@"\d{1,3}")]
    private static partial Regex Number();

    /// <summary>Notes which parts the current findings are about, so that their outlines say so.</summary>
    private void Mark(List<Finding> findings)
    {
        var marked = new Dictionary<char, Severity>();
        foreach (var finding in findings)
        {
            if (finding.Severity < Severity.Warning) continue;
            // By rule; a finding about no one part (the display, a power plan, the pace of frames) marks none.
            // Notes, such as a drive or the card simply being busy, are not trouble and mark nothing.
            char part = finding.Id.Split(':')[0] switch
            {
                "cpu-saturated" or "cpu-thread-limited" or "cpu-clock-low" or "processor-held-back" or "processor-queue" or "background-cpu" or "driver-time" => 'c',
                "gpu-throttled" or "vram-nearly-full" or "encoder-overloaded" or "background-gpu" => 'g',
                "commit-nearly-full" => 'm',
                _ => ' ',
            };
            if (part != ' ' && finding.Severity > marked.GetValueOrDefault(part)) marked[part] = finding.Severity;
        }
        bool same = marked.Count == _marked.Count && marked.All(m => _marked.GetValueOrDefault(m.Key) == m.Value);
        _marked = marked;
        if (!same) InkAll();
    }

    protected override Material? MarkFor(string tag)
    {
        if (_marked.Count == 0 || tag.StartsWith("app:", StringComparison.Ordinal) || !_marked.TryGetValue(tag[0], out var severity)) return null;
        return severity == Severity.Critical ? Look.InkBad : Look.InkWarn;
    }

    private void ShowThreads(double[] cores)
    {
        if (cores.Length == 0) return;
        // The number of threads is fixed for a machine, so this runs once. A pretend processor has its own number.
        if (_tiles.Count == 0) BuildTiles(KeepProcessorName && _cpu.Threads.Count > 0 ? _cpu.Threads.Count : cores.Length);
        for (int i = 0; i < _tiles.Count; i++) _tiles[i].Load.Want = Math.Clamp(cores[i % cores.Length], 0, 100) / 100;
    }

    /// <summary>The name of the card the readings are of, or "" while there are none.</summary>
    public string CardRead { get; private set; } = "";

    internal override string Census => base.Census + $", fans at {_coolerTurn.Angle:0.0} and {_cardTurnA.Angle:0.0}";

    /// <summary>The card that is drawn.</summary>
    public CardModel CardDrawn => _cardMade.Model;

    private int? _stayWith; // the card the drawing before this one was showing

    private void ShowCard(Snapshot s)
    {
        var gpu = s.Gpus.Count > 0 ? s.Gpus.MaxBy(g => g.UtilPercent) : null;
        if (gpu is null)
        {
            // Only NVIDIA's driver is asked for readings, but Windows gives every card's name.
            _gpuText.Text = _gpuName.Length > 0 ? ShortName(_gpuName) + "\nnot read" : "not read";
            _vramText.Text = "not read";
            _gpuScale.Value.Want = _vram.Value.Want = _cardFan.Want = 0;
            Paint(_fins, Look.Metal);
            _cardRead = false;
            return;
        }
        _cardRead = true;
        // The drawing shows the busiest card, so a click on it must open that card's figures.
        // Another card takes its place only when clearly busier, or two at the same load would swap all the time.
        int shown = _stayWith ?? _card;
        _stayWith = null;
        if (shown < s.Gpus.Count && gpu.UtilPercent < s.Gpus[shown].UtilPercent + 10) gpu = s.Gpus[shown];
        int card = Math.Max(0, s.Gpus.IndexOf(gpu));
        if (card != _card)
        {
            foreach (string figure in (string[])["util", "temp", "vram"]) Retag($"gpu.{_card}.{figure}", $"gpu.{card}.{figure}");
            _card = card;
        }
        CardRead = gpu.Name;
        if (!KeepCardName) _gpuName = gpu.Name;

        _gpuScale.Value.Want = Math.Clamp(gpu.UtilPercent, 0, 100) / 100;
        _vram.Value.Want = gpu.VramTotalBytes > 0 ? Math.Clamp((double)gpu.VramUsedBytes / gpu.VramTotalBytes, 0, 1) : 0;
        Paint(_fins, gpu.TemperatureC is { } t ? Look.HeatMaterial((t - 35) / 50) : Look.Metal);
        _cardFan.Want = Math.Clamp(gpu.FanPercent ?? 0, 0, 100) / 100;
        string first = $"{gpu.UtilPercent:0}%" + (gpu.TemperatureC is { } c ? $"  ·  {c:0} °C" : "");
        string second = string.Join("  ·  ", new[] { gpu.PowerWatts is { } w ? $"{w:0} W" : "", gpu.FanPercent is { } f ? $"fans {f:0}%" : "" }.Where(x => x.Length > 0));
        // The name is given here and not on the card, where it would be small and at a slant.
        _gpuText.Text = string.Join("\n", new[] { ShortName(_gpuName), first, second }.Where(x => x.Length > 0));
        _vramText.Text = gpu.VramTotalBytes > 0 ? $"{Gb(gpu.VramUsedBytes)} of {Gb(gpu.VramTotalBytes)} GB" : "not read";
    }

    /// <summary>Set when the card is a pretend one, whose name the readings do not carry.</summary>
    public bool KeepCardName { get; init; }

    /// <summary>The same for the processor.</summary>
    public bool KeepProcessorName { get; init; }

    /// <summary>A card's name as people say it: "RTX 2070 SUPER", "RX 7900 XTX", "Arc B580".</summary>
    public static string ShortName(string name)
    {
        string brief = Regex.Replace(Tidy(name), @"\b(NVIDIA|AMD|Intel|GeForce|Laptop GPU)\b", "", RegexOptions.IgnoreCase);
        // "Radeon" goes only where a model follows that says as much; "Radeon Graphics" is all the name there is.
        brief = Regex.Replace(brief, @"\bRadeon (?=RX|R\d|HD|VII|Pro)|(?<=\d\w*) Graphics\b", "", RegexOptions.IgnoreCase);
        return Regex.Replace(brief, @"\s+", " ").Trim();
    }

    private void FillSticks()
    {
        for (int i = 0; i < _stickCells.Count; i++) _stickCells[i].Value.Want = Math.Clamp(_memoryUsed * _stickCells.Count - i, 0, 1);
    }

    private void ShowDisks(List<DiskInfo> disks)
    {
        var shown = disks.Take(MaxDisks).ToList();
        // A disk's name starts with the number Windows gives the drive: "0 C:".
        string Kind(DiskInfo d) => Number().Match(d.Name) is { Success: true, Index: 0 } n ? _driveKinds.GetValueOrDefault(int.Parse(n.Value), "") : "";
        // Rebuilt only when a drive comes or goes, or what it is becomes known.
        string shape = string.Join("|", shown.Select((d, i) => DiskCode(d.Name, i) + Kind(d)));
        if (shape != _diskShape)
        {
            _diskShape = shape;
            foreach (var old in _disks)
            {
                foreach (var part in old.Parts) Remove(part);
                Remove(old.Label);
            }
            _disks.Clear();
            for (int i = 0; i < shown.Count; i++) _disks.Add(AddDisk(i, shown.Count, Kind(shown[i]), $"disk.{DiskCode(shown[i].Name, i)}.busy"));
            InkAll();
        }
        for (int i = 0; i < shown.Count; i++)
        {
            _disks[i].Busy.Value.Want = Math.Clamp(shown[i].ActivePercent, 0, 100) / 100;
            string more = i == shown.Count - 1 && disks.Count > shown.Count ? $"   and {disks.Count - shown.Count} more" : "";
            _disks[i].Text.Text = $"{DiskCode(shown[i].Name, i)}  {shown[i].ActivePercent:0}%{more}";
        }
    }

    private void ShowPrograms(Snapshot s, IReadOnlySet<string> onRecord, IReadOnlyCollection<HoldRecord>? held, IReadOnlySet<string>? watched)
    {
        // A program is every process of that name: Chrome is one block on the rail, not forty. Only the heaviest
        // processes are sent one by one, so memory comes from the totals by program, which count them all.
        var names = StringComparer.OrdinalIgnoreCase;
        var totals = s.Programs.GroupBy(p => p.Name, names).ToDictionary(g => g.Key, g => g.First(), names);
        var sent = s.Processes.Where(p => p.Pid != 0 && p.Name.Length > 0).ToLookup(p => p.Name, names);
        var onHold = (held ?? []).GroupBy(h => h.Program, names).ToDictionary(g => g.Key, g => g.First(), names);
        var programs = sent.Select(g => g.Key).Concat(totals.Keys).Concat(onHold.Keys).Where(n => n.Length > 0).Distinct(names)
            .Select(name =>
            {
                var parts = sent[name];
                var total = totals.GetValueOrDefault(name);
                long memory = total?.PrivateBytes ?? Math.Max(parts.Sum(p => p.PrivateBytes), onHold.GetValueOrDefault(name)?.PrivateBytes ?? 0);
                return (Name: name, Cpu: parts.Any() ? parts.Sum(p => p.CpuPercent) : total?.CpuPercent ?? 0,
                    Gpu: parts.Select(p => p.GpuPercent).DefaultIfEmpty(total?.GpuPercent ?? 0).Max(), Private: memory,
                    Primary: parts.Any(p => p.Pid == s.Workload.PrimaryPid));
            })
            .Select(p => (p, Held: onHold.ContainsKey(p.Name), Watched: watched?.Contains(p.Name) == true))
            // What is held is always shown, however quiet; what is watched is whenever the collector reports it;
            // then whatever weighs most on the machine.
            .OrderByDescending(x => x.Held).ThenByDescending(x => x.Watched || x.p.Primary)
            .ThenByDescending(x => x.p.Cpu + x.p.Gpu / 4 + x.p.Private / (double)(1L << 30) * 2)
            .Take(MaxPrograms).ToList();

        bool changed = false;
        foreach (var slot in _programs)
        {
            if (slot.Name.Length == 0 || programs.Exists(x => string.Equals(x.p.Name, slot.Name, StringComparison.OrdinalIgnoreCase))) continue;
            Unplug(slot);
            changed = true;
        }

        var shown = new List<Wired>();
        foreach (var (p, isHeld, isWatched) in programs)
        {
            // A program keeps its socket for as long as it is shown, so the eye can find it again.
            var slot = Array.Find(_programs, o => string.Equals(o.Name, p.Name, StringComparison.OrdinalIgnoreCase)) ?? Array.Find(_programs, o => o.Name.Length == 0);
            if (slot is null) continue;
            if (slot.Name.Length == 0)
            {
                slot.Name = p.Name;
                slot.Text.Text = Short(p.Name);
                slot.Label.Shown = Options.Programs;
                foreach (var model in (GeometryModel3D[])[slot.Block, slot.Edges, slot.Wire]) SetTag(model, "app:" + p.Name);
                changed = true;
            }

            bool recorded = onRecord.Contains(p.Name);
            Color color = isHeld ? Look.Held : p.Primary ? Look.Focus : recorded ? Look.OnRecord : isWatched ? Look.Watched : p.Gpu >= 5 ? Look.Gpu : Look.Cpu;
            if (color != slot.Color || isHeld != slot.Held)
            {
                slot.Color = color;
                slot.Held = isHeld;
                slot.Block.Material = Look.Flat(color);
                slot.Wire.Material = isHeld ? Look.Empty : Look.Flat(Look.Mix(color, Look.SheetColor, 0.38));
                slot.Text.Foreground = Look.Solid(Look.Word(color));
            }
            // Where there is not room for every name, the ones in a colour of their own go first.
            slot.Label.Weight = (color != Look.Cpu && color != Look.Gpu ? 40 : 20) - slot.Slot;
            slot.Raised.Want = isHeld ? 1 : 0;
            // Height follows memory evenly up to 12 GB: twice as tall is twice as much.
            slot.Height.Want = 0.07 + 1.5 * Math.Clamp(p.Private / (double)(12L << 30), 0, 1);
            slot.Speed = isHeld || p.Cpu < 0.05 ? 0 : Math.Min(6, 0.5 + p.Cpu * 0.16);

            double memory = s.Memory.TotalBytes > 0 ? 100.0 * p.Private / s.Memory.TotalBytes : 0;
            var leans = p.Gpu >= 5 && p.Gpu >= p.Cpu && p.Gpu >= memory ? Leans.Graphics : p.Cpu >= 1 && p.Cpu >= memory ? Leans.Processor : Leans.Memory;
            // A wire is moved only when the program has leaned the other way for three samples running, so one
            // that sits on the line does not swap back and forth.
            slot.MaybeFor = leans == slot.On ? 0 : leans == slot.Maybe ? slot.MaybeFor + 1 : 1;
            slot.Maybe = leans;
            if (slot.On == Leans.Nothing || slot.MaybeFor >= 3) Rewire(slot, leans);
            shown.Add(new Wired(p.Name, color, p.Cpu, p.Gpu, p.Private, p.Primary, recorded, isHeld, isWatched));
        }
        Programs = shown;
        if (!changed) return;
        DrawSockets();
        TagsMoved();
    }

    /// <summary>Empties a socket: its program is no longer among those shown.</summary>
    private void Unplug(Program slot)
    {
        slot.Name = "";
        slot.Height.Want = slot.Raised.Want = slot.Drawn.Want = slot.Speed = 0;
        slot.On = slot.Maybe = Leans.Nothing;
        slot.MaybeFor = 0;
        slot.Label.Shown = false;
        foreach (var model in (GeometryModel3D[])[slot.Block, slot.Edges, slot.Wire]) SetTag(model, null);
    }

    // --- frames ---

    protected override void Frame(double dt, bool snap)
    {
        double k = Ease(dt), turn = snap ? 0 : dt * Pace;

        _cpuScale.Step(k, snap);
        _gpuScale.Step(k, snap);
        _vram.Step(k, snap);
        _commit.Step(k, snap);
        foreach (var cells in _stickCells) cells.Step(k, snap);
        var card = _cardRead ? Look.HeatMaterial(_gpuScale.Value.Now) : Look.Empty;
        Paint(_cardChip, card);
        if (_cardGlow is not null) Paint(_cardGlow, card);
        foreach (var ring in _gpuRings) Paint(ring, card);
        foreach (var ring in _cpuRings) Paint(ring, Look.HeatMaterial(_cpuLoad.Now));
        DrawHoses();
        StepTiles(k, snap);

        _cpuLoad.Step(k, snap);
        _cardFan.Step(k, snap);
        // Never so fast that a blade reaches the place of the next one between two frames: past that a fan
        // seems to stand still or to turn backwards. The speeds are chosen for that at the full pace; at a calm
        // one, where a frame is five or ten times as long, the step itself is held under it (FramePacing.Step),
        // so a busy fan turns as far as it can be seen to and no further.
        _coolerTurn.Angle = (_coolerTurn.Angle + FramePacing.Step((90 + 340 * _cpuLoad.Now) * _speed * turn, 360.0 / 9)) % 360;
        // The driver does report the card's fans, so they stand still when they do, unless the user wants them turning.
        double cardTurn = FramePacing.Step((Options.CardFans == "always" ? 70 + 480 * _cardFan.Now : 550 * _cardFan.Now) * _speed * _cardPace * turn, 360.0 / _cardBlades);
        _cardTurnA.Angle = (_cardTurnA.Angle + cardTurn) % 360;
        _cardTurnB.Angle = (_cardTurnB.Angle - cardTurn) % 360;

        foreach (var disk in _disks)
        {
            disk.Busy.Step(k, snap);
            disk.Platter.Angle = (disk.Platter.Angle + FramePacing.Step(420 * disk.Busy.Value.Now * turn, 90)) % 360;
        }

        // The marks on a cable are evenly spaced and move as one: after one gap each stands where the next one
        // stood, so the row slides by a fraction of a gap and starts again.
        _inTravel = (_inTravel + FramePacing.Step(_inSpeed * turn, PacketGap)) % PacketGap;
        _outTravel = (_outTravel + FramePacing.Step(_outSpeed * turn, PacketGap)) % PacketGap;
        _in.OffsetX = _inTravel;
        _out.OffsetX = -_outTravel;

        StepPrograms(k, turn, snap);
    }

    private void StepTiles(double k, bool snap)
    {
        if (_tiles.Count == 0) return;
        // With the lid on there is no room for the tiles, so they stand up as it leaves.
        double room = Math.Clamp((_lid.Pull.Y * _lid.Out - _package.Pull.Y * _package.Out) / (TileHeight + 0.1), 0, 1);
        bool moved = room != _tilesOut;
        _tilesOut = room;
        foreach (var tile in _tiles)
        {
            moved |= tile.Load.Step(k, snap);
            Paint(tile.Model, Look.HeatMaterial(tile.Load.Now));
        }
        if (!moved) return;
        var edges = new Draft();
        foreach (var tile in _tiles)
        {
            double height = (0.03 + (TileHeight - 0.03) * tile.Load.Now) * room + 0.002;
            tile.Height.ScaleY = height;
            edges.BoxLines(tile.Foot.Left, TileFloor, tile.Foot.Top, tile.Foot.Right, TileFloor + height, tile.Foot.Bottom, Ink.Dark, Draft.Fine);
        }
        _tileEdges.Geometry = edges.DarkLines;
    }

    private void StepPrograms(double k, double turn, bool snap)
    {
        var marks = new Draft();
        foreach (var slot in _programs)
        {
            if (slot.Height.Step(k, snap)) DrawBlock(slot);
            if (slot.Raised.Step(k, snap)) slot.Lift.OffsetY = 0.6 * slot.Raised.Now;
            if (slot.Drawn.Step(k * 0.6, snap)) DrawWire(slot);

            if (slot.Speed <= 0 || slot.Drawn.Now < 0.98 || slot.Length <= 0) continue;
            double gap = slot.Length / Math.Max(1, Math.Round(slot.Length / 3.2));
            slot.Travel = (slot.Travel + FramePacing.Step(slot.Speed * turn, gap)) % gap;
            for (double at = slot.Travel; at < slot.Length; at += gap)
            {
                var p = Along(slot.Route, at);
                marks.Block(Look.Bone, p.X, 0.03, p.Z, 0.12, 0.05, 0.12, Ink.None);
            }
        }
        _marks.Geometry = marks.Solid;
    }

    private static void Paint(GeometryModel3D model, Material material)
    {
        if (!ReferenceEquals(model.Material, material)) model.Material = material;
    }

    // --- small helpers ---

    // The catalog knows a disk by its first drive letter, or by its number when it has none.
    private static string DiskCode(string name, int index)
    {
        foreach (char c in name)
            if (char.IsAsciiLetter(c) && name.IndexOf(c) + 1 < name.Length && name[name.IndexOf(c) + 1] == ':') return char.ToUpperInvariant(c).ToString();
        return Number().Match(name) is { Success: true, Index: 0 } number ? int.Parse(number.Value).ToString() : index.ToString();
    }

    private static double FlowSpeed(double bytesPerSecond) =>
        bytesPerSecond < 512 ? 0 : Math.Clamp(Math.Log10(bytesPerSecond / 512) * 0.55, 0.12, 3.2);

    private static string Gb(long bytes) => (bytes / (double)(1L << 30)).ToString("0.0");

    private static string Rate(double bytesPerSecond) => bytesPerSecond switch
    {
        >= 1 << 20 => $"{bytesPerSecond / (1 << 20):0.0} MB/s",
        >= 1 << 10 => $"{bytesPerSecond / (1 << 10):0} KB/s",
        _ => $"{bytesPerSecond:0} B/s",
    };

    private static string Short(string name) =>
        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
}
