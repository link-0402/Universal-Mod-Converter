namespace UniversalModConverter.Core;

/// <summary>
/// An option of a new mod to rename once the run has planned: what it is called in the source, what
/// its idle is now, the locations that idle has now, and where the preview says so.
/// </summary>
internal sealed record OptionRename(ModContainer Source, string Name, IReadOnlySet<string> Locations, List<PlanChange> Changes);

public sealed partial class AnimationConversionPlanner
{
    private sealed partial class Session
    {
        /// <summary>
        /// Notes the options of the new mod that are named exactly after the idle slot this swap takes
        /// them from ("Idle 3", "Standing idle 3"), to be named after the one they go to. Any other
        /// name is the author's own and stays.
        /// </summary>
        private void NoteOptionNames(List<Provider> providers)
        {
            if (_request.Operation != AnimationOperation.Swap || InSlotGroups || _request.EveryVersion || _request.StaysAtSource ||
                Variants is not [var variant] || IdleOf(providers[0].Path.Location) is not { } from ||
                providers.Any(p => IdleOf(p.Path.Location) != from))
                return;
            var locations = variant.AllDestinations.ToHashSet(StringComparer.Ordinal);
            var to = locations.Select(IdleOf).Distinct().ToList() is [{ } only] ? only : ((string Family, int Index)?)null;
            foreach (var container in providers.Select(p => p.Container).DistinctBy(c => c.Address))
                if (Renamed(Json.GetString(container.Node["Name"]) ?? string.Empty) is { } name)
                    _context.OptionRenames.Add(new OptionRename(container, name, locations, _plan.Changes));
            _context.AddFinalizerOnce("option-names", mod => RenameOptions(mod, _context.OptionRenames));

            string? Renamed(string name)
            {
                if (name.Equals(IdleSlots.SlotLabel(from.Family, from.Index), StringComparison.OrdinalIgnoreCase)) return variant.Label;
                foreach (var word in new[] { "Idle", IdleSlots.GetFamily(from.Family)!.Label })
                    if (name.Equals($"{word} {from.Index}", StringComparison.OrdinalIgnoreCase))
                        return to is { } slot && slot.Family == from.Family ? $"{name[..word.Length]} {slot.Index}" : variant.Label;
                return null;
            }
        }

        private static (string Family, int Index)? IdleOf(string location)
            => location.StartsWith(LoopRoles.BodyPrefix, StringComparison.Ordinal) &&
               IdleSlots.TryDescribe(location[LoopRoles.BodyPrefix.Length..], out var family, out var index, out _)
                ? (family, index)
                : null;

        /// <summary>
        /// Renames the noted options whose animations are all where their conversion put them: one that
        /// was taken back left none, and one that holds another idle too is about more than this one.
        /// An option keeps its name where another of its group would then have the same.
        /// </summary>
        private static void RenameOptions(PenumbraMod mod, IEnumerable<OptionRename> noted)
        {
            foreach (var group in mod.Groups)
            {
                var names = new Dictionary<ModContainer, OptionRename>();
                foreach (var option in group.Containers)
                {
                    var animations = option.FileEntries().Select(e => PapPath.TryParse(e.Key, out var path) ? path.Location : null)
                        .OfType<string>().ToList();
                    if (animations.Count > 0 && noted.FirstOrDefault(r => r.Source.Address == option.Address && r.Source.Label == option.Label &&
                                                                          animations.All(r.Locations.Contains)) is { } rename)
                        names[option] = rename;
                }

                string NameOf(ModContainer option)
                    => names.TryGetValue(option, out var rename) ? rename.Name : Json.GetString(option.Node["Name"]) ?? string.Empty;
                while (names.Keys.FirstOrDefault(o => group.Containers.Any(other => other != o &&
                           NameOf(other).Equals(NameOf(o), StringComparison.OrdinalIgnoreCase))) is { } taken)
                    names.Remove(taken);

                foreach (var (option, rename) in names)
                {
                    rename.Changes.Add(new PlanChange("Group", option.Label, "option name", rename.Name));
                    option.Node["Name"] = rename.Name;
                }
            }
        }
    }
}
