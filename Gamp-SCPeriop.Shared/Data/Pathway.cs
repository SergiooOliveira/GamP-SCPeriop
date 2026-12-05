using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace GamP_SCPeriop.Shared.Data
{
    public class Pathway
    {
        public int Id { get; set; }

        [Required]
        public string Title { get; set; } = string.Empty;
        public int MinimumPassScore { get; set; } = 50;
        public int MinimumApprovalScore { get; set; } = 80;
        public int ProfessorId { get; set; }
        public User? Professor { get; set; }
        public bool IsArchived { get; set; } = false;

        // Only a label of where the pathway came from: its modules are copies, so template changes never reach it
        public int? PathwayTemplateId { get; set; }

        public List<Module> Modules { get; set; } = new();

        public DateTime? StartDate { get; set; }
        public DateTime? EndDate { get; set; }

        [NotMapped]
        public int TotalProgress
        {
            get
            {
                if (Modules == null || !Modules.Any()) return 0;

                return (int)Modules.Average(m => m.ProgressPercentage);
            }
        }

        [NotMapped]
        public string Status => TotalProgress == 100 ? "Concluído" : TotalProgress > 0 ? "Em curso" : "Por iniciar";
    }
}
