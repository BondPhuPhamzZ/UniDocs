using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using UniDocs.Models;

namespace UniDocs.Data
{
    public class UniSeedData
    {
        public static async Task SeedAsync(AppDbContext context, IServiceProvider serviceProvider)
        {
            var securityService = serviceProvider.GetRequiredService<UniDocs.Services.SecurityService>();

            await DatabaseUpgrade.RunAsync(context);

            // TK Admin 
            var settings = serviceProvider.GetRequiredService<IConfiguration>();
            var email = settings["BootstrapAdmin:Email"];
            var password = settings["BootstrapAdmin:Password"];
            if (!string.IsNullOrWhiteSpace(email) && !string.IsNullOrWhiteSpace(password)
                && !await context.Users.AnyAsync(u => u.Email == email))
            {
                var adminUser = new User()
                {
                    FirstName = "Admin",
                    LastName = "System",
                    Email = email,
                    PasswordHash = securityService.HashPassword(password),
                    Role = UniDocs.Models.Enums.RoleEnum.Admin,
                    IsActive = true
                };
                await context.Users.AddAsync(adminUser);
            }

            // Sample courses for an empty database only. Courses removed by an administrator stay removed.
            if (!await context.Courses.AnyAsync())
            {
                await context.Courses.AddRangeAsync(
                    new Course { CourseCode = "IT04", CourseName = "Lập trình Web nâng cao", Department = "CNTT"},
                    new Course { CourseCode = "IT05", CourseName = "Công nghệ phần mềm", Department = "CNTT" },
                    new Course { CourseCode = "IT06", CourseName = "Mạng máy tính", Department = "CNTT" }
                );
            }

            await context.SaveChangesAsync();

        }
    }
}
