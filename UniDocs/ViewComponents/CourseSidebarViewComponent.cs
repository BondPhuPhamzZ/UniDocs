using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using UniDocs.Data;

namespace UniDocs.ViewComponents
{
    public class CourseSidebarViewComponent : ViewComponent
    {
        private readonly AppDbContext _context;

        public CourseSidebarViewComponent(AppDbContext context)
        {
            _context = context;
        }

        public async Task<IViewComponentResult> InvokeAsync()
        {
            var courses = await _context.Courses
                .AsNoTracking().OrderBy(c => c.CourseName).ThenBy(c => c.Id)
                .Select(c => new ViewModels.CourseSidebarItem(c.Id, c.CourseName,
                    c.Documents.Count(d => d.Status == Models.Enums.DocumentStatusEnum.Approved)))
                .ToListAsync();

            return View("~/Views/Shared/Components/CourseSideBar/Default.cshtml", courses);
        }

    }

}
