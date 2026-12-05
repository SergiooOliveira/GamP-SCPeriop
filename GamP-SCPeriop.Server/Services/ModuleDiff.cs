using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;

namespace GamP_SCPeriop.Server.Services
{
    /// <summary>
    /// Compares a student's module copy with the pathway module it was made from and returns the whole copy as a tree
    /// with change markers: added, renamed, re-weighted, and removed items (put back in, marked). Each change gets its own
    /// Key so it can be accepted or discarded on its own; the children of an added or removed group belong to the group's change.
    /// </summary>
    public static class ModuleDiff
    {
        public static ModuleTreeDto Snapshot(Module copy, IReadOnlyList<ModuleComponent> copyComponents, IReadOnlyList<ModuleComponent> baseComponents)
        {
            var copyById = copyComponents.ToDictionary(c => c.Id);
            var baseById = baseComponents.ToDictionary(b => b.Id);
            var match = new Dictionary<int, ModuleComponent>();   // copy id → base component
            var matchedBase = new HashSet<int>();

            // 1. Copies made since copies remember their origin
            foreach (var c in copyComponents)
            {
                if (c.OriginalComponentId is int originalId && baseById.TryGetValue(originalId, out var b) && matchedBase.Add(b.Id))
                    match[c.Id] = b;
            }

            // 2. Older copies: same stage, same parent title, same title
            foreach (var c in copyComponents.Where(c => c.OriginalComponentId == null && !match.ContainsKey(c.Id)))
            {
                var b = baseComponents.FirstOrDefault(b => !matchedBase.Contains(b.Id)
                    && b.Stage == c.Stage
                    && Same(b.Title, c.Title)
                    && Same(ParentTitle(b, baseById), ParentTitle(c, copyById)));
                if (b != null && matchedBase.Add(b.Id)) match[c.Id] = b;
            }

            var stages = copyComponents.Select(c => c.Stage).Concat(baseComponents.Select(b => b.Stage)).Distinct().OrderBy(s => (int)s);

            return new ModuleTreeDto
            {
                ModuleId = copy.Id,
                Title = copy.Title,
                Weight = copy.Weight,
                Stages = stages.Select(stage => new StageTreeDto
                {
                    Stage = stage,
                    Items = CopyChildren(null, stage, insideChange: false)
                        .Concat(RemovedBaseChildren(null, stage, insideChange: false))
                        .ToList()
                }).ToList()
            };

            List<ItemTreeDto> CopyChildren(int? parentId, Shared.Enum.ModuleStage stage, bool insideChange) => copyComponents
                .Where(c => c.ParentComponentId == parentId && (parentId != null || c.Stage == stage))
                .OrderBy(c => c.OrderIndex).ThenBy(c => c.Id)
                .Select(c => FromCopy(c, insideChange))
                .ToList();

            ItemTreeDto FromCopy(ModuleComponent c, bool insideChange)
            {
                var item = new ItemTreeDto { Id = c.Id, Title = c.Title, Weight = c.Weight };
                if (!match.TryGetValue(c.Id, out var b))
                {
                    item.Change = ItemChange.Added;
                }
                else
                {
                    if (c.Title.Trim() != b.Title.Trim()) { item.Change = ItemChange.Renamed; item.OldTitle = b.Title; }
                    if (Math.Abs(c.Weight - b.Weight) > 0.001f)
                    {
                        if (item.Change == ItemChange.None) item.Change = ItemChange.WeightChanged;
                        item.OldWeight = b.Weight;
                    }
                }
                if (item.Change != ItemChange.None && !insideChange) item.Key = Guid.NewGuid().ToString("N");

                var childrenInsideChange = insideChange || item.Change == ItemChange.Added;
                item.Children = CopyChildren(c.Id, c.Stage, childrenInsideChange);
                if (b != null) item.Children.AddRange(RemovedBaseChildren(b.Id, c.Stage, childrenInsideChange));
                return item;
            }

            IEnumerable<ItemTreeDto> RemovedBaseChildren(int? baseParentId, Shared.Enum.ModuleStage stage, bool insideChange) => baseComponents
                .Where(b => b.ParentComponentId == baseParentId && (baseParentId != null || b.Stage == stage) && !matchedBase.Contains(b.Id))
                .OrderBy(b => b.OrderIndex).ThenBy(b => b.Id)
                .Select(b => Removed(b, insideChange));

            ItemTreeDto Removed(ModuleComponent b, bool insideChange) => new()
            {
                Title = b.Title,
                Weight = b.Weight,
                Change = ItemChange.Removed,
                Key = insideChange ? null : Guid.NewGuid().ToString("N"),
                Children = baseComponents.Where(child => child.ParentComponentId == b.Id)
                    .OrderBy(child => child.OrderIndex)
                    .Select(child => Removed(child, insideChange: true))
                    .ToList()
            };
        }

        /// <summary>
        /// Unmarks the changes an earlier proposal from the same copy already carried (whatever came of it), so they are not sent
        /// twice. A change left inside an unmarked group (a new child of an already proposed group) becomes a change of its own.
        /// </summary>
        public static void DropAlreadyProposed(ModuleTreeDto snapshot, IEnumerable<ModuleTreeDto> earlier)
        {
            var seen = earlier.SelectMany(e => e.Stages.SelectMany(s => Signatures(s.Stage, null, s.Items))).ToHashSet();
            foreach (var stage in snapshot.Stages) Walk(stage.Stage, null, stage.Items, insideChange: false);

            void Walk(Shared.Enum.ModuleStage stage, string? parent, List<ItemTreeDto> items, bool insideChange)
            {
                foreach (var item in items)
                {
                    if (item.Change != ItemChange.None && seen.Contains(Signature(stage, parent, item)))
                    {
                        item.Change = ItemChange.None;
                        item.Key = null;
                        item.OldTitle = null;
                        item.OldWeight = null;
                    }
                    if (item.Change != ItemChange.None && !insideChange) item.Key ??= Guid.NewGuid().ToString("N");
                    Walk(stage, item.Title, item.Children, insideChange || item.Change != ItemChange.None);
                }
            }
        }

        private static IEnumerable<string> Signatures(Shared.Enum.ModuleStage stage, string? parent, List<ItemTreeDto> items) =>
            items.SelectMany(i => (i.Change == ItemChange.None ? Enumerable.Empty<string>() : new[] { Signature(stage, parent, i) })
                .Concat(Signatures(stage, i.Title, i.Children)));

        private static string Signature(Shared.Enum.ModuleStage stage, string? parent, ItemTreeDto item) =>
            $"{(int)stage}|{parent?.Trim().ToLowerInvariant()}|{item.Title.Trim().ToLowerInvariant()}|{item.Change}|{item.Weight:0.##}";

        private static string? ParentTitle(ModuleComponent c, IReadOnlyDictionary<int, ModuleComponent> all) =>
            c.ParentComponentId is int parentId && all.TryGetValue(parentId, out var parent) ? parent.Title : null;

        private static bool Same(string? a, string? b) =>
            string.Equals(a?.Trim(), b?.Trim(), StringComparison.OrdinalIgnoreCase);
    }
}
