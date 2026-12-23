using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace UniversalModConverter.Core;

public sealed record GearConversionRequest(GearItem Source, GearItem Target, ConversionOutputMode Mode)
{
    /// <summary>
    /// Added to the mod: the option the converted item's new files go into instead of beside the
    /// source's (see <see cref="Core.ConvertedOption"/>), or null to add them beside.
    /// </summary>
    public ConvertedOptionRequest? ConvertedOption { get; init; }

    /// <summary>
    /// A race conversion: the item stays the same (<see cref="Target"/> is <see cref="Source"/>),
    /// and the model the mod ships for one race becomes another race's, reshaped for it. Null for
    /// a conversion to another item.
    /// </summary>
    public GearRaceChange? Race { get; init; }
}

public sealed class GearConversionPlan : ModFilePlan
{
    internal GearConversionPlan(GearConversionRequest request, PenumbraMod result) : base(result)
    {
        Request = request;
    }

    public GearConversionRequest Request { get; }

    public override ConversionOutputMode Mode => Request.Mode;

    /// <summary>Where the converted item's own option went, when it got one (see <see cref="Core.ConvertedOption"/>).</summary>
    public ConvertedOptionPlacement? ConvertedPlacement { get; internal set; }

    /// <summary>Source game path → target game path for every converted resource.</summary>
    public Dictionary<string, string> GamePathMap { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The mod file each converted model came from, by the container holding it and the model's
    /// target game path. Converting renames paths but never reorders meshes or parts, so the
    /// source file shows the same parts at the same indices; the Parts window previews them
    /// on a character wearing the source item.
    /// </summary>
    public Dictionary<(ContainerAddress Container, string TargetPath), string> ModelSources { get; } = [];
}

/// <summary>
/// Plans gear (equipment, accessory and facewear) conversions on game paths, the only
/// thing Penumbra and the game resolve. Local file names are arbitrary and never used to
/// decide what belongs to an item.
///
/// The dependency walk mirrors the game: a model at <c>{root}/model/...</c> loads its
/// short material names from <c>{root}/material/v{IMC MaterialId}/</c>, materials load
/// full texture paths, and VFX load full texture paths. Every resource reached this way
/// that lives under the source root and is supplied by the mod is retargeted to the
/// target root. Only the models the mod ships are converted; vanilla resources those
/// models depend on (materials the mod does not ship) are copied from the game so the
/// target never references files that do not exist.
/// </summary>
public sealed partial class GearConversionPlanner(IGameFileProvider game)
{
    /// <summary>Plans one conversion on its own, finishing the mod definition as it goes.</summary>
    public GearConversionPlan Plan(string modDirectory, GearConversionRequest request)
    {
        var context = new ModPlanContext(modDirectory, request.Mode);
        var plan = Plan(context, request);
        context.RunFinalizers();
        return plan;
    }

    /// <summary>
    /// Plans one conversion into a shared context. The caller runs the finalizers once every
    /// conversion of the run has been planned.
    /// </summary>
    public GearConversionPlan Plan(ModPlanContext context, GearConversionRequest request)
    {
        if (context.Mode != request.Mode)
            throw new ArgumentException("The request and the planning context disagree about the output mode.",
                nameof(request));
        return new Session(game, context, request).Run();
    }

    [GeneratedRegex(@"/material/v(?<variant>\d{4})/(?<name>[^/]+)$", RegexOptions.CultureInvariant)]
    internal static partial Regex MaterialPathRegex();

    [GeneratedRegex(@"/vfx/eff/v[ea](?<id>\d{4})\.avfx$", RegexOptions.CultureInvariant)]
    private static partial Regex VfxPathRegex();

    private sealed record FileProvider(ModContainer Container, string Key, string Local, string FullPath);

    private sealed record SwapProvider(ModContainer Container, string Key, string Target);

    private sealed partial class Session
    {
        private readonly ModPlanContext _context;
        private readonly string _root;
        private readonly GearConversionRequest _request;
        private readonly GearItem _src;
        private readonly GearItem _tgt;
        private readonly GearPathEndpoint _srcEp;
        private readonly GearPathEndpoint _tgtEp;
        private readonly string _srcRoot;
        private readonly PenumbraMod _mod;
        private readonly GearConversionPlan _plan;

        private readonly Dictionary<string, List<FileProvider>> _files = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<SwapProvider>> _swaps = new(StringComparer.Ordinal);
        private readonly PlanFiles _contents;

        /// <summary>Source path → target path for resources under the source root.</summary>
        private readonly Dictionary<string, string> _map = new(StringComparer.Ordinal);

        /// <summary>Mod-supplied resources outside the source root the conversion needs unchanged.</summary>
        private readonly HashSet<string> _dependencies = new(StringComparer.Ordinal);

        /// <summary>Vanilla resources (source path → bytes) the target needs in the default container.</summary>
        private readonly SortedDictionary<string, byte[]> _generated = new(StringComparer.Ordinal);

        private ushort _sourceVariant;
        private ImcEntry _sourceEntry;

        /// <summary>The game's own entry of the source variant, or null when it has none.</summary>
        private ImcEntry? _sourceVanilla;

        /// <summary>Material folders options switch the source variant to, besides the default one.</summary>
        private readonly SortedSet<int> _optionMaterialIds = [];

        /// <summary>
        /// IMC entries options and IMC groups can give the source variant instead of the default
        /// one. Their VFX and decals are loaded by ID, which no file references.
        /// </summary>
        private readonly List<ImcEntry> _optionEntries = [];
        private readonly SortedDictionary<ushort, ImcEntry> _targetImc = new();

        /// <summary>A race conversion's races, or null for a conversion to another item.</summary>
        private readonly GearRaceChange? _race;

        public Session(IGameFileProvider game, ModPlanContext context, GearConversionRequest request)
        {
            _context = context;
            _root = context.ModDirectory;
            _request = request;
            _src = request.Source;
            _tgt = request.Target;
            _srcEp = _src.PathEndpoint;
            _tgtEp = _tgt.PathEndpoint;
            _srcRoot = _src.Root;
            _race = request.Race;
            _mod = context.Source;
            _plan = new GearConversionPlan(request, context.Result);
            _contents = new PlanFiles(_root, game, _plan, missingBlocks: false);
            foreach (var file in context.InputFiles) _plan.InputFiles.Add(file);
        }

        private bool EditsSourceMod => _request.Mode.EditsSourceMod();

        /// <summary>
        /// Additive mode: the source item keeps working, so nothing is moved or removed and the
        /// converted paths are added to the containers the source paths already live in.
        /// </summary>
        private bool KeepsSource => _request.Mode.KeepsSource();

        /// <summary>The definition before this conversion, when its new files get an option of their own.</summary>
        private PenumbraMod? _before;

        public GearConversionPlan Run()
        {
            if (_race is { } race)
            {
                if (GearRaceConversion.BlockReason(_src, _tgt, race) is { } reason)
                {
                    Block("race_conversion", reason);
                    return _plan;
                }
            }
            else if (_src.SetId == _tgt.SetId && _src.Slot == _tgt.Slot && _src.IsAccessory == _tgt.IsAccessory)
            {
                Block("identical_roots", "Source and target are the same item slot.");
                return _plan;
            }

            if (_src.Slot == GearSlot.Glasses != (_tgt.Slot == GearSlot.Glasses) &&
                _src.SetId == _tgt.SetId && _src.Slot.Suffix() == _tgt.Slot.Suffix())
            {
                Block("identical_roots", "Head and facewear with the same model ID share every game path.");
                return _plan;
            }

            // In a run, the result already holds what the earlier conversions made.
            if (KeepsSource && _request.ConvertedOption != null) _before = _plan.Result.Clone();
            IndexContainers();
            if (_race != null && !PrepareRaceConversion()) return _plan;
            ResolveVariants();
            SeedAndWalk();

            // Vanilla copies alone are not a conversion: the mod itself must change the item.
            if (!HasModContent())
            {
                Block("empty_plan", $"This mod does not change {Describe(_src)}; there is nothing to convert.");
                return _plan;
            }

            RenameLeftRingRetextures();
            foreach (var (source, target) in _map) _plan.GamePathMap[source] = target;
            foreach (var (source, target) in _map)
                if (source.EndsWith(".mdl", StringComparison.Ordinal) && _files.TryGetValue(source, out var models))
                    foreach (var model in models)
                        _plan.ModelSources.TryAdd((model.Container.Address, target), model.FullPath);
            var rewritten = RewriteContents();
            if (_plan.HasBlockers) return _plan;

            if (EditsSourceMod) BuildInPlace(rewritten);
            else BuildNewMod(rewritten);
            return _plan;
        }

        private bool HasModContent()
            => _map.Keys.Any(k => _files.ContainsKey(k) || _swaps.ContainsKey(k)) ||
               _mod.Containers.Any(c => c.ManipulationEntries().Any(m =>
                   GearManipulations.Retarget(m, _src, _tgt, _sourceVariant, TargetVariants).Kind != RetargetKind.Unrelated)) ||
               _mod.Groups.Any(g => g.IsImc && GearManipulations.ImcGroupMatches(g.Node, _src, _sourceVariant));

        // ── IMC variants ────────────────────────────────────────────────────

        /// <summary>
        /// Determines the source look (IMC entry of the chosen source variant, including the
        /// mod's own overrides) and every variant of the target set. All target variants are
        /// pointed at the source look so every item sharing the target model shows the
        /// converted model with a material set that exists.
        /// </summary>
        private void ResolveVariants()
        {
            _sourceVariant = _src.Variant > 0 ? _src.Variant : (ushort)1;
            var sourceRows = ReadImc(_src);
            if (sourceRows.TryGetValue(_sourceVariant, out var vanilla)) _sourceVanilla = vanilla;
            else
                Warn("source_imc_missing",
                    $"No IMC entry exists for {Describe(_src)}; assuming material folder v0001 with all attributes visible.");
            var look = GearLook.Of(_mod, sourceRows, _src);
            _sourceEntry = look.Entry ?? new ImcEntry(1, 0, 0x3FF, 0, 0, 0);

            // Options may point the source variant at material folders of their own. Their IMC
            // entries are retargeted along with it, so the target needs those folders too.
            foreach (var (_, entry) in look.Options) AddOptionEntry(entry);
            // So may IMC groups, which win over the default option's entry.
            foreach (var (_, given) in look.Groups)
                if (given is { } entry) AddOptionEntry(entry);

            foreach (var (variant, entry) in ReadImc(_tgt)) _targetImc[variant] = entry;
            if (_targetImc.Count == 0)
                Warn("target_imc_missing", $"No IMC data could be read for {Describe(_tgt)}; only variant {TargetVariant} is redirected.");

            if (_sourceEntry.MaterialAnimationId != 0)
                Warn("material_animation",
                    $"The source variant uses material animation {_sourceEntry.MaterialAnimationId}; animation files are not relocated.");

            void AddOptionEntry(ImcEntry entry)
            {
                _optionEntries.Add(entry);
                if (entry.MaterialId > 0 && entry.MaterialId != _sourceEntry.MaterialId)
                    _optionMaterialIds.Add(entry.MaterialId);
            }
        }

        private ushort TargetVariant => _tgt.Variant > 0 ? _tgt.Variant : (ushort)1;

        private IReadOnlyList<ushort> TargetVariants
            => _targetImc.Count > 0 ? _targetImc.Keys.ToArray() : [TargetVariant];

        private Dictionary<ushort, ImcEntry> ReadImc(GearItem item) => GameMetadata.ReadImcRows(Game(GearSlots.ImcFile(item)), item.Slot);

        // ── Helpers ─────────────────────────────────────────────────────────

        private byte[]? Local(string fullPath) => _contents.Local(fullPath);

        private byte[]? Game(string path) => _contents.Game(path);

        private void Warn(string code, string message) => _plan.Report(code, message, false);

        private void Block(string code, string message) => _plan.Report(code, message, true);

        private static string Describe(GearItem item) => $"{item.Slot} {item.PathEndpoint.Token} (variant {item.Variant})";
    }
}
