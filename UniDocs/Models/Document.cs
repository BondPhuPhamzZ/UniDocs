using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;

namespace UniDocs.Models
{
    public class Document
    {
        [Key]
        public int Id { get; set; }

        [Required(ErrorMessage = "Document title is required")]
        [MaxLength(100, ErrorMessage = "Document title cannot exceed 100 characters")]
        public string Title { get; set; } = string.Empty;

        [MaxLength(500, ErrorMessage = "Description cannot exceed 500 characters")]
        public string Description { get; set; } = string.Empty;

        public string DocType { get; set; } = string.Empty;

        [MaxLength(20, ErrorMessage = "Invalid academic year")]
        public string AcademicYear { get; set; } = string.Empty;

        [Required]
        public string FilePath { get; set; } = string.Empty;

        public DateTime UploadDate { get; set; } = Services.VietnamTime.Now;

        public int DownloadCount { get; set; } = 0;

        public Enums.DocumentStatusEnum Status { get; set; } = Enums.DocumentStatusEnum.Pending;

        // SHA-256 of the file. Null for documents uploaded before duplicate detection existed.
        [MaxLength(64)]
        public string? ContentHash { get; set; }

        // Set when an administrator removes the document, so the same file cannot be shared again.
        public bool RemovedByAdmin { get; set; }

        // Folded copy for searching, maintained by AppDbContext. See LibrarySearch.SearchText.
        public string SearchText { get; private set; } = string.Empty;

        public int UserId { get; set; }
        [ForeignKey("UserId")]
        public User? User { get; set; }

        public int CourseId { get; set; }
        [ForeignKey("CourseId")]
        public Course? Course { get; set; }


        public void RefreshSearchText() => SearchText = Services.LibrarySearch.SearchText(Title, Description);

        public ICollection<SavedDocument> SavedDocuments { get; set; } = new List<SavedDocument>();

    }
}
