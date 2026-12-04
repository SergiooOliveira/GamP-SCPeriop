using GamP_SCPeriop.Server.Services;
using GamP_SCPeriop.Shared.Data;
using GamP_SCPeriop.Shared.Entity.Model;
using GamP_SCPeriop.Shared.Enum;

namespace GamP_SCPeriop.Tests
{
    public class ModuleDiffTests
    {
        private const ModuleStage PA = ModuleStage.PraticaAssistida;
        private const ModuleStage OP = ModuleStage.ObservacaoPassiva;

        // Base (pathway module): PA "Mesa" 50, "Contagem" 50, group "Ghaf" with "Débitos"; OP "Observar" 100
        private static List<ModuleComponent> Base() => new()
        {
            new() { Id = 1, Title = "Mesa", Stage = PA, Weight = 50, OrderIndex = 0 },
            new() { Id = 2, Title = "Contagem", Stage = PA, Weight = 50, OrderIndex = 1 },
            new() { Id = 3, Title = "Ghaf", Stage = PA, Weight = 0, OrderIndex = 2 },
            new() { Id = 4, Title = "Débitos", Stage = PA, Weight = 100, OrderIndex = 0, ParentComponentId = 3 },
            new() { Id = 5, Title = "Observar", Stage = OP, Weight = 100, OrderIndex = 0 }
        };

        // A copy that mirrors the base (ids 101.., OriginalComponentId set unless old)
        private static List<ModuleComponent> Copy(bool withOriginalIds = true) => Base().Select(b => new ModuleComponent
        {
            Id = b.Id + 100,
            Title = b.Title,
            Stage = b.Stage,
            Weight = b.Weight,
            OrderIndex = b.OrderIndex,
            ParentComponentId = b.ParentComponentId + 100,
            OriginalComponentId = withOriginalIds ? b.Id : null
        }).ToList();

        private static ModuleTreeDto Diff(List<ModuleComponent> copy) =>
            ModuleDiff.Snapshot(new Module { Id = 900, Title = "Instrumentação", Weight = 100 }, copy, Base());

        private static IEnumerable<ItemTreeDto> All(ModuleTreeDto tree) =>
            tree.Stages.SelectMany(s => s.Items).SelectMany(i => new[] { i }.Concat(i.Children));

        private static ItemTreeDto Find(ModuleTreeDto tree, string title) => All(tree).Single(i => i.Title == title);

        [Fact]
        public void Unchanged_copy_has_no_markers()
        {
            var tree = Diff(Copy());

            Assert.All(All(tree), i => { Assert.Equal(ItemChange.None, i.Change); Assert.Null(i.Key); });
            Assert.Equal(new[] { OP, PA }, tree.Stages.Select(s => s.Stage));
            Assert.Equal(new[] { "Mesa", "Contagem", "Ghaf" }, tree.Stages.Single(s => s.Stage == PA).Items.Select(i => i.Title));
        }

        [Fact]
        public void Added_removed_renamed_and_reweighted_are_marked()
        {
            var copy = Copy();
            copy.Single(c => c.Title == "Mesa").Title = "Mesa operatória";
            copy.Single(c => c.Title == "Contagem").Weight = 40;
            copy.RemoveAll(c => c.Title == "Débitos");
            copy.Add(new ModuleComponent { Id = 200, Title = "Verificar o instrumental", Stage = PA, Weight = 0, ParentComponentId = 101, OrderIndex = 0 });

            var tree = Diff(copy);

            var renamed = Find(tree, "Mesa operatória");
            Assert.Equal(ItemChange.Renamed, renamed.Change);
            Assert.Equal("Mesa", renamed.OldTitle);
            var reweighted = Find(tree, "Contagem");
            Assert.Equal(ItemChange.WeightChanged, reweighted.Change);
            Assert.Equal(50, reweighted.OldWeight);
            var removed = Find(tree, "Débitos");
            Assert.Equal(ItemChange.Removed, removed.Change);
            Assert.Contains(removed, Find(tree, "Ghaf").Children);
            var added = Find(tree, "Verificar o instrumental");
            Assert.Equal(ItemChange.Added, added.Change);
            Assert.Contains(added, renamed.Children);

            var changed = All(tree).Where(i => i.Change != ItemChange.None).ToList();
            Assert.Equal(4, changed.Count);
            Assert.All(changed, i => { Assert.False(string.IsNullOrEmpty(i.Key)); Assert.Equal(ChangeDecision.Pending, i.Decision); });
            Assert.Equal(4, changed.Select(i => i.Key).Distinct().Count());
        }

        [Fact]
        public void Added_group_keeps_its_children_under_one_change()
        {
            var copy = Copy();
            copy.Add(new ModuleComponent { Id = 300, Title = "Carro de anestesia", Stage = PA, Weight = 20, OrderIndex = 3 });
            copy.Add(new ModuleComponent { Id = 301, Title = "Verificar oxigénio", Stage = PA, Weight = 100, ParentComponentId = 300 });

            var tree = Diff(copy);

            var group = Find(tree, "Carro de anestesia");
            Assert.Equal(ItemChange.Added, group.Change);
            Assert.NotNull(group.Key);
            var child = Assert.Single(group.Children);
            Assert.Equal(ItemChange.Added, child.Change);
            Assert.Null(child.Key); // decided together with its group
        }

        [Fact]
        public void Old_copies_without_original_ids_match_by_title()
        {
            var copy = Copy(withOriginalIds: false);
            copy.Single(c => c.Title == "Contagem").Weight = 40;

            var tree = Diff(copy);

            Assert.Equal(ItemChange.WeightChanged, Find(tree, "Contagem").Change);
            Assert.Equal(ItemChange.None, Find(tree, "Débitos").Change);
            Assert.DoesNotContain(All(tree), i => i.Change == ItemChange.Removed || i.Change == ItemChange.Added);
        }

        [Fact]
        public void All_differences_since_the_pathway_are_shown_after_several_saves()
        {
            var copy = Copy();
            copy.Add(new ModuleComponent { Id = 400, Title = "Primeira nota", Stage = PA, Weight = 0, OrderIndex = 3, CreatedById = 7 });
            copy.Add(new ModuleComponent { Id = 401, Title = "Segunda nota", Stage = OP, Weight = 0, OrderIndex = 1, CreatedById = 7 });

            var tree = Diff(copy);

            Assert.Equal(ItemChange.Added, Find(tree, "Primeira nota").Change);
            Assert.Equal(ItemChange.Added, Find(tree, "Segunda nota").Change);
        }
    }
}
