using System;
using System.IO;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

/// <summary>Where the plan is written: the output mode, the new mod's name, and what the plan holds for the output options.</summary>
public sealed partial class ConverterSession
{
    /// <summary>Where gear, model and animation conversions write.</summary>
    public ConversionOutputMode OutputMode => Config.OutputMode;

    /// <summary>How a texture fan-out adds its paths; see <see cref="UsesTextureOutput"/>.</summary>
    public TextureFanOutLayout TextureLayout => Config.TextureLayout;

    /// <summary>
    /// Whether a texture fan-out is written to a new mod, a copy of this one with the paths added,
    /// instead of this mod. Either way the source keeps working, so only these two apply to it.
    /// </summary>
    public bool TextureAsNewMod => Config.TextureAsNewMod;

    /// <summary>
    /// Whether the plan is a texture fan-out, which has output choices of its own. It runs on its
    /// own like every customization conversion, so one fan-out entry decides; with nothing
    /// planned yet, the selected source does.
    /// </summary>
    public bool UsesTextureOutput => _queue.Count > 0 ? RunEntries.Any(e => e.CanFanOut) : CanFanOutTextures;

    /// <summary>The output mode the plan actually runs with.</summary>
    public ConversionOutputMode EffectiveOutputMode => UsesTextureOutput
        ? TextureAsNewMod ? ConversionOutputMode.NewMod : ConversionOutputMode.AddToMod
        : OutputMode;

    /// <summary>
    /// Whether a new mod holds only what the plan converts, rather than a copy of the whole mod
    /// with it converted in it.
    /// </summary>
    public bool NewModOnlyConverted => Config.NewModOnlyConverted;

    /// <summary>
    /// Whether the new mod is a copy of the whole mod, converted the way converting in place
    /// would. A fan-out has output choices of its own and always copies the whole mod.
    /// </summary>
    public bool NewModKeepsWholeMod
        => EffectiveOutputMode.IsNewMod() && !NewModOnlyConverted && !UsesTextureOutput;

    /// <summary>
    /// The mode the planners see: <see cref="EffectiveOutputMode"/>, except that a new mod
    /// keeping the whole mod is planned like converting in place (see <see cref="ConversionTask.PlanMode"/>).
    /// What a conversion does to the source follows this, not where it is written.
    /// </summary>
    public ConversionOutputMode PlanOutputMode => NewModKeepsWholeMod ? ConversionOutputMode.InPlace : EffectiveOutputMode;

    /// <summary>
    /// Whether a conversion added to this mod puts the files it makes new (the converted model,
    /// copies it patched) into an option of their own, instead of beside the original's.
    /// </summary>
    public bool AddToModOwnOption => Config.AddToModOwnOption;

    /// <summary>
    /// Whether <see cref="AddToModOwnOption"/> means anything for the plan: it is added to this
    /// mod, and holds gear or a hair, face, tail or ear. Animations have option groups of their
    /// own, and a fan-out only adds paths to the mod's own files.
    /// </summary>
    public bool OwnOptionApplies
        => EffectiveOutputMode == ConversionOutputMode.AddToMod && !UsesTextureOutput &&
           (OutputContents.HasFlag(PlanContents.Gear) || OutputContents.HasFlag(PlanContents.Customization));

    public string NewModName { get; private set; } = string.Empty;

    public string? NewModPath => NewModPathFor(NewModName);

    /// <summary>Where a new mod named <paramref name="name"/> is created: beside this mod, in a folder of that name.</summary>
    private string? NewModPathFor(string name)
    {
        if (!HasMod || string.IsNullOrWhiteSpace(name)) return null;
        var parent = Path.GetDirectoryName(ModDirectory.TrimEnd('\\', '/'));
        return string.IsNullOrEmpty(parent) ? null : Path.Combine(parent, ModConverterService.SanitizeFolderName(name));
    }

    /// <summary>
    /// What the plan converts, so the output options can say what each does with it. Like the
    /// output mode it follows the ticked entries, or the selection while nothing is planned.
    /// </summary>
    public PlanContents OutputContents
    {
        get
        {
            if (_queue.Count == 0)
                return Source is { } source
                    ? source.Animation is { } animation ? SelectionContents(animation) : ContentsOf(source.Kind, null)
                    : PlanContents.None;
            var groups = RunSwapGroups(); // Forgets what older groups held.
            return _runContents ??= groups.Aggregate(PlanContents.None, (all, g) => all | ContentsOf(g[0].Kind, RunRequest(g)));
        }
    }

    private PlanContents ContentsOf(AssetKind kind, AnimationConversionRequest? request) => kind switch
    {
        AssetKind.Animation => AnimationContents(request),
        _ when CustomizationKinds.IsCustomization(kind) => PlanContents.Customization,
        _ => PlanContents.Gear,
    };

    /// <summary>The customization the plan converts, as a sentence names it ("hair", "Viera ear"), or null.</summary>
    public string? OutputCustomizationName
    {
        get
        {
            var kinds = _queue.Count > 0
                ? RunEntries.Where(e => CustomizationKinds.IsCustomization(e.Kind)).Select(e => e.Kind).Distinct().ToList()
                : Source is { IsCustomization: true } source ? [source.Kind] : [];
            // A run of several kinds (a hair and a tail) has no one name.
            if (kinds.Count > 1) return "customization";
            var kind = kinds.Count == 1 ? kinds[0] : (AssetKind?)null;
            return kind switch
            {
                null                => null,
                AssetKind.VieraEar  => "Viera ear",
                { } other           => CustomizationKinds.Get(other).DisplayName.ToLowerInvariant(),
            };
        }
    }

    public void SetOutputMode(ConversionOutputMode mode)
    {
        if (mode == OutputMode) return;
        Config.OutputMode = mode;
        Config.Save();
        MarkPlanDirty(); // The gear plan depends on the output mode.
    }

    public void SetNewModOnlyConverted(bool onlyConverted)
    {
        if (onlyConverted == NewModOnlyConverted) return;
        Config.NewModOnlyConverted = onlyConverted;
        Config.Save();
        MarkPlanDirty(); // Keeping the whole mod plans the conversions as in place.
    }

    public void SetAddToModOwnOption(bool ownOption)
    {
        if (ownOption == AddToModOwnOption) return;
        Config.AddToModOwnOption = ownOption;
        Config.Save();
        MarkPlanDirty(); // Where the new files go is part of the plan.
    }

    public void SetTextureLayout(TextureFanOutLayout layout)
    {
        if (layout == TextureLayout) return;
        Config.TextureLayout = layout;
        Config.Save();
        MarkPlanDirty();
    }

    public void SetTextureAsNewMod(bool asNewMod)
    {
        if (asNewMod == TextureAsNewMod) return;
        Config.TextureAsNewMod = asNewMod;
        Config.Save();
        MarkPlanDirty();
    }

    public void SetNewModName(string name)
    {
        NewModName = name;
        _newModNameIsDefault = false;
    }

    public void ResetNewModName()
    {
        _newModNameIsDefault = true;
        RefreshDefaultNewModName();
    }

    /// <summary>Ends every suggested new mod name, so a converted copy never takes its source's name.</summary>
    private const string NewModNameSuffix = " - UMC";

    private void RefreshDefaultNewModName()
    {
        if (!_newModNameIsDefault) return;
        if (!HasMod)
        {
            NewModName = string.Empty;
            return;
        }

        var run = RunEntries.ToList();
        var label = run.Count switch
        {
            0 => string.Empty,
            1 => run[0].CanFanOut ? $"+ {run[0].Target.Detail}" : run[0].Target.Name,
            _ => $"{run.Count} conversions",
        };
        var name = (label.Length == 0 ? ModName : $"{ModName} ({label})") + NewModNameSuffix;

        // A suggestion is never a folder that already exists, such as the one the last conversion
        // created: it is numbered instead. Checked on disk, not through PathExists, whose answers
        // may predate a conversion that has only just finished.
        var suggested = name;
        for (var number = 2; number < 100 && NewModPathFor(suggested) is { } path && (Directory.Exists(path) || File.Exists(path)); number++)
            suggested = $"{name} ({number})";
        NewModName = suggested;
    }

    /// <summary>The plan itself changed: its entries, the output mode or the mod.</summary>
    private void MarkPlanDirty()
    {
        _planVersion++;
        MarkDirty();
    }

    private void MarkDirty()
    {
        _lastInputChange = DateTime.UtcNow;
        RefreshDefaultNewModName();
    }
}
