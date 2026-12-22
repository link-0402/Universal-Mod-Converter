using System;
using System.Collections.Generic;
using System.Linq;
using UniversalModConverter.Core;
using UniversalModConverter.Models;
using UniversalModConverter.Services;

namespace UniversalModConverter.Session;

/// <summary>
/// Converting several things in one pass. The queue holds conversions the user has locked in;
/// while it is non-empty, Preview and Apply work on it and the From/To cards only decide what
/// gets added next. That keeps "what will happen" in one place instead of splitting it between
/// the queue and a half-configured live selection.
/// </summary>
public sealed partial class ConverterSession
{
    private readonly List<QueuedConversion> _queue = [];

    public IReadOnlyList<QueuedConversion> Queue => _queue;

    /// <summary>
    /// The queued conversions the next run converts: the ticked ones. Whatever belongs to the run
    /// as a whole (its output mode, the option group it adds, its default name) follows these
    /// alone, or an unticked entry would change how the ticked ones are written.
    /// </summary>
    private IEnumerable<QueuedConversion> RunEntries => _queue.Where(e => e.Enabled);

    /// <summary>Why the current selection cannot be queued, or null.</summary>
    public string? EnqueueBlockReason
    {
        get
        {
            if (SelectionBlockReason is { } reason) return reason;
            if (Source is not { } source) return "Select a source item first.";
            // Hair, face, tail, ear and skin conversions patch files on disk instead of producing a
            // file plan, so they cannot be merged with gear or animations. Added to this mod they
            // only add files and paths, so several of them can run together (see
            // ModConverterService.PlanCustomizationRun); a retexture fan-out still runs on its own.
            if (_queue.FirstOrDefault(e => e.CanFanOut) is { } fanOut)
                return $"The plan holds a {CustomizationKinds.Get(fanOut.Kind).DisplayName.ToLowerInvariant()} retexture, " +
                       "which has to run on its own. Convert it first, or remove it.";
            if (source.IsCustomization && source.CanFanOut && _queue.Count > 0)
                return $"{CustomizationKinds.Get(source.Kind).DisplayName} retextures have to run on their own. Clear the plan first.";
            if (_queue.FirstOrDefault(e => CustomizationKinds.IsCustomization(e.Kind)) is { } customization && !source.IsCustomization)
                return $"The plan holds a {CustomizationKinds.Get(customization.Kind).DisplayName.ToLowerInvariant()} conversion, " +
                       "which can only run together with other hair, face, tail, ear and skin conversions. Convert it first, or remove it.";
            if (source.IsCustomization && _queue.Any(e => !CustomizationKinds.IsCustomization(e.Kind)))
                return $"{CustomizationKinds.Get(source.Kind).DisplayName} conversions can only run together with other hair, face, " +
                       "tail, ear and skin conversions. Clear the plan first.";
            // A race conversion keeps the item, so it does not combine with one moving the item away.
            if (!source.IsCustomization && source.Animation == null &&
                _queue.FirstOrDefault(e => SameGearSource(e.Task, source) && IsRaceConversion(e.Task) != IsGearRaceConversion) is { } other)
                return IsGearRaceConversion
                    ? $"The plan converts this item to another item ({other.Description}). Converting it to another race has to run separately."
                    : $"The plan converts this item to another race ({other.Description}). Converting it to another item has to run separately.";
            if (source.IsCustomization && _queue.Any(e => SameCustomizationTarget(e.Task)))
                return $"The plan already converts something into {RaceLabel(TargetRace)} {TargetOptionLabel}; " +
                       "two conversions cannot add the same target.";
            // Choosing the version here would add the same expression a second time, overlapping the first.
            if (source.Animation is { } animation && ExpressionAtSource(animation) &&
                _queue.Any(e => NeedsSourceChoice(e) && e.Task.AnimationRequest!.SourceLocations.SequenceEqual(animation.Locations)))
                return "This expression is already in the plan without a version chosen; choose it there, under \"Take it from\".";
            var description = Describe(source);
            if (_queue.Any(e => e.Description == description))
                return "This conversion is already in the plan.";
            return null;
        }
    }

    /// <summary>Whether a queued gear conversion takes the same item (slot and model) as <paramref name="source"/>.</summary>
    private static bool SameGearSource(ConversionTask task, DetectedItem source)
        => task.Kind is AssetKind.Gear or AssetKind.Facewear && task.Slot == source.Slot && task.OldIdPadded == source.ModelIdPadded;

    /// <summary>Whether a queued gear conversion moves the item's model to another race.</summary>
    private static bool IsRaceConversion(ConversionTask task)
        => task.Kind is AssetKind.Gear or AssetKind.Facewear && task.TargetGenderRace != null;

    /// <summary>Whether a queued customization conversion adds the target the cards have chosen.</summary>
    private bool SameCustomizationTarget(ConversionTask task)
        => CustomizationKinds.IsCustomization(task.Kind) && task.TextureRequest == null &&
           (task.TargetCustomizationKind ?? task.Kind) == TargetCustomizationKind && task.TargetGenderRace == TargetRace &&
           ushort.TryParse(task.NewIdPadded, out var id) && id == TargetCustomizationId;

    /// <summary>
    /// Whether a queued animation still needs the version a new option group uses, which none was
    /// chosen for when it was added to the plan because the output mode was another then: an
    /// expression attached where the animation is, added to this mod, or an idle that now plays
    /// in more than one slot (slot groups), while several options have their own version of it.
    /// </summary>
    public bool NeedsSourceChoice(QueuedConversion entry)
    {
        if (entry.SourceChoices.Length <= 1 || entry.Task.AnimationRequest is not { SourceContainer: null, EveryVersion: false } request)
            return false;
        if (EffectiveOutputMode == ConversionOutputMode.AddToMod && request.ExpressionAtSource ||
            request.ForMode(PlanOutputMode).InSlotGroups)
            return true;
        // Swaps to several emotes become slot groups too; a version chosen on one row serves them all.
        var group = SwapChoiceGroup(entry);
        return group.Count > 1 && group.All(e => e.Task.AnimationRequest is { SourceContainer: null, EveryVersion: false });
    }

    /// <summary>
    /// The ticked entries planned together with <paramref name="entry"/>, itself included: swaps of
    /// one animation to different emotes, which become one choice (see
    /// <see cref="AnimationSwapChoices"/>). Just the entry when it goes alone.
    /// </summary>
    public IReadOnlyList<QueuedConversion> SwapChoiceGroup(QueuedConversion entry)
        => entry.Enabled && RunSwapGroups().FirstOrDefault(g => g.Contains(entry)) is { } group
            ? group
            : [entry];

    private (int Version, ConversionOutputMode Mode, List<List<QueuedConversion>> Groups)? _runSwapGroups;

    /// <summary>
    /// The ticked entries grouped as they are planned (see <see cref="SwapChoiceGroup"/>), kept until
    /// the plan or the output mode changes: every plan row asks each frame, and a queue of a swap to
    /// every looped emote is long.
    /// </summary>
    private List<List<QueuedConversion>> RunSwapGroups()
    {
        if (_runSwapGroups is not { } cached || cached.Version != _planVersion || cached.Mode != PlanOutputMode)
            _runSwapGroups = cached = (_planVersion, PlanOutputMode, ModConverterService.SwapChoiceGroups([.. RunEntries], PlanOutputMode));
        return cached.Groups;
    }

    /// <summary>The request a group of <see cref="SwapChoiceGroup"/> is planned as: its entries' combined, or the one's own.</summary>
    private AnimationConversionRequest? RunRequest(IReadOnlyList<QueuedConversion> group)
        => group.Count > 1
            ? AnimationSwapChoices.Combine([.. group.Select(e => e.Task.AnimationRequest!)], PlanOutputMode, group[0].Source.Name)
            : group[0].Task.AnimationRequest;

    /// <summary>Chooses the version a queued expression's option group uses; see <see cref="NeedsSourceChoice"/>.</summary>
    public void ChooseQueueEntrySource(Guid id, AnimationProvider provider)
    {
        if (_queue.FirstOrDefault(e => e.Id == id) is not { } entry || !NeedsSourceChoice(entry) ||
            !entry.SourceChoices.Contains(provider) || entry.Task.AnimationRequest is not { } request)
            return;
        var suffix = VersionSuffix(provider.Label);
        entry.Task.AnimationRequest = request with
        {
            SourceContainer = provider.Address,
            Description     = request.Description + suffix,
        };
        entry.Description += suffix;
        MarkPlanDirty();
    }

    /// <summary>Locks the current selection in and leaves the cards free for the next one.</summary>
    public void EnqueueCurrent()
    {
        if (EnqueueBlockReason != null || Source is not { } source) return;
        var task = BuildTask(source);
        if (task.Kind == AssetKind.Animation && task.AnimationRequest == null) return;

        _queue.Add(new QueuedConversion
        {
            Kind          = task.Kind,
            Description   = Describe(source),
            Source        = SideOf(source),
            Target        = TargetSide(source),
            Task          = task,
            // The output mode may still change to one that puts the expression, or the idle's slots,
            // into an option group, and a swap to an emote may meet one to another emote.
            SourceChoices = source.Animation is { HasVariants: true } animation &&
                            (ExpressionAtSource(animation) || TargetsSlots(animation) ||
                             AnimationSwapChoices.CanJoin(task.AnimationRequest))
                ? animation.Providers
                : [],
        });
        MarkPlanDirty();
    }

    /// <summary>
    /// Why none of the ticked emotes can be added to the plan right now, or null. What only stops
    /// some of them is said by <see cref="EnqueueTickedEmotes"/>.
    /// </summary>
    public string? EnqueueTickedBlockReason
        => _tickedEmotes.Count == 0 ? "Tick the emotes to add first."
            : Runner.IsBusy ? "Wait for the current operation to finish."
            : ModError ?? ExpressionBlockReason();

    /// <summary>
    /// Adds a swap to every ticked emote (see <see cref="AnimationTickedEmotes"/>) to the plan, one
    /// entry each, in the emote list's order, as if each had been chosen and added in turn. Those
    /// that cannot be added are skipped and stay ticked, and the chosen emote stays as it was.
    /// Returns why emotes were skipped, or null.
    /// </summary>
    public string? EnqueueTickedEmotes()
    {
        if (Source?.Animation is not { Kind: AnimationSourceKind.Emote } || EnqueueTickedBlockReason != null ||
            !GameData.Animations.EmotesReady)
            return null;
        var chosen = AnimationTargetEmote;
        var skipped = new List<(string Emote, string Reason)>();
        try
        {
            foreach (var emote in GameData.Animations.Emotes.Where(e => _tickedEmotes.Contains(e.Id)).ToList())
            {
                AnimationTargetEmote = emote.Id;
                if (EnqueueBlockReason is { } reason)
                {
                    skipped.Add((emote.Name, reason));
                    continue;
                }
                EnqueueCurrent();
                _tickedEmotes.Remove(emote.Id);
            }
        }
        finally
        {
            AnimationTargetEmote = chosen;
        }
        MarkDirty();
        return skipped.Count == 0
            ? null
            : $"{skipped.Count} not added. " + string.Join(" ", skipped.GroupBy(s => s.Reason, s => s.Emote)
                .Select(g => $"{string.Join(", ", g)}: {g.Key}"));
    }

    public void RemoveFromQueue(Guid id)
    {
        if (_queue.RemoveAll(e => e.Id == id) > 0) MarkPlanDirty();
    }

    public void SetQueueEntryEnabled(Guid id, bool enabled)
    {
        if (_queue.FirstOrDefault(e => e.Id == id) is not { } entry || entry.Enabled == enabled) return;
        entry.Enabled = enabled;
        MarkPlanDirty();
    }

    public void ClearQueue()
    {
        _keepResultThroughPreview = false;
        if (_queue.Count == 0) return;
        _queue.Clear();
        MarkPlanDirty();
    }

    /// <summary>The whole run in one line, for the log and the history record.</summary>
    public string DescribeQueue()
    {
        var enabled = _queue.Where(e => e.Enabled).Select(e => e.Description).ToList();
        return enabled.Count switch
        {
            0 => "nothing",
            <= 3 => string.Join(" + ", enabled),
            _ => string.Join(" + ", enabled.Take(3)) + $" + {enabled.Count - 3} more",
        };
    }

    /// <summary>The source item as the summary shows it.</summary>
    private static ConversionSide SideOf(DetectedItem source) => new()
    {
        Icon   = source.Icon,
        Kind   = source.Kind,
        Name   = source.ItemName,
        Detail = source.Animation is { } animation
            ? animation.Races.Length == 1 ? RaceLabel(animation.Races[0]) : $"{animation.Races.Length} races"
            : source.IsCustomization
                ? RaceLabel(source.GenderRace ?? 0)
                : $"{(source.IsAccessory ? 'a' : 'e')}{source.ModelIdDisplay}",
    };

    /// <summary>What the current inputs would convert the source into, as the summary shows it.</summary>
    private ConversionSide TargetSide(DetectedItem source)
    {
        if (source.Animation is { } animation)
            return new ConversionSide
            {
                Kind   = AssetKind.Animation,
                Name   = AnimationNameLabel(animation),
                Detail = AnimationTargetDetail(animation),
            };
        if (source.IsCustomization)
            return source.CanFanOut
                ? new ConversionSide
                {
                    Kind   = TargetCustomizationKind,
                    Name   = CustomizationKinds.Get(TargetCustomizationKind).DisplayName,
                    Detail = DescribeTextureTargets(),
                }
                : new ConversionSide
                {
                    Kind   = TargetCustomizationKind,
                    Name   = $"{CustomizationKinds.Get(TargetCustomizationKind).DisplayName} {TargetCustomizationId:D4}",
                    Detail = RaceLabel(TargetRace),
                };
        if (IsGearRaceConversion)
            return new ConversionSide
            {
                Icon   = source.Icon,
                Kind   = source.Kind,
                Name   = source.ItemName,
                Detail = RaceLabel(GearTargetRace),
            };
        return TargetItem is { } item
            ? new ConversionSide
            {
                Icon   = item.Icon,
                Kind   = source.Kind,
                Name   = item.Name,
                Detail = $"{(item.IsAccessory ? 'a' : 'e')}{item.ModelIdDisplay}",
            }
            : new ConversionSide { Kind = source.Kind, Name = "?" };
    }
}
