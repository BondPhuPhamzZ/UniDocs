using System.ComponentModel.DataAnnotations;

namespace UniDocs.ViewModels
{
    public class ReportViewModel
    {
        [Range(1, int.MaxValue)]
        public int DocumentId { get; set; }

        [Required(ErrorMessage = "Reason is required.")]
        [StringLength(200)]
        public string Reason { get; set; } = string.Empty;
    }
}
