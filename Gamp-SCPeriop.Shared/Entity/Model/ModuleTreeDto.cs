using GamP_SCPeriop.Shared.Enum;

namespace GamP_SCPeriop.Shared.Entity.Model
{
    public enum ItemChange { None, Added, Removed, Renamed, WeightChanged }

    public enum ChangeDecision { Pending, Accepted, Discarded }

    /// <summary>
    /// A module as stages → items → sub-items. Used to edit a student's copy, to snapshot a proposal
    /// (with change markers) and to edit a template module when merging proposals.
    /// </summary>
    public class ModuleTreeDto
    {
        public int ModuleId { get; set; }
        public string Title { get; set; } = string.Empty;
        public float Weight { get; set; }
        public List<StageTreeDto> Stages { get; set; } = new();
    }

    public class StageTreeDto
    {
        public ModuleStage Stage { get; set; }
        public bool Locked { get; set; }          // stage ended (supervisors cannot change it)
        public List<ItemTreeDto> Items { get; set; } = new();
    }

    public class ItemTreeDto
    {
        public int? Id { get; set; }              // null = new item
        public string Title { get; set; } = string.Empty;
        public float Weight { get; set; }         // 0 = descriptive (guidance, not graded)
        public bool IsDescriptive => Weight == 0;
        public bool Locked { get; set; }          // read-only for this user
        public bool CanRemove { get; set; }

        // Proposal snapshots only
        public ItemChange Change { get; set; }
        public string? OldTitle { get; set; }
        public float? OldWeight { get; set; }
        public string? Key { get; set; }          // identifies one change, so it can be decided on its own
        public ChangeDecision Decision { get; set; }

        public List<ItemTreeDto> Children { get; set; } = new();
    }
}
