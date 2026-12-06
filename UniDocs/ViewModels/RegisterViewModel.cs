using System.ComponentModel.DataAnnotations;

namespace UniDocs.ViewModels
{
    public class RegisterViewModel
    {
        [Required, StringLength(50)]
        public string FirstName { get; set; } = "";

        [Required, StringLength(50)]
        public string LastName { get; set; } = "";

        [Required, EmailAddress, StringLength(256)]
        public string Email { get; set; } = "";

        [Required, DataType(DataType.Password)]
        [StringLength(72, MinimumLength = 8, ErrorMessage = "Password must be 8 to 72 characters.")]
        public string Password { get; set; } = "";

        [Required, Compare("Password", ErrorMessage = "The passwords do not match.")]
        public string ConfirmPassword { get; set; } = "";

        [StringLength(100)]
        public string? University { get; set; }

    }
}
