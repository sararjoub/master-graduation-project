using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public static class AcademicPathCatalogue
{
    public static IQueryable<Skill> Candidates(ApplicationDbContext db, int categoryId, int? subCategoryId = null)
    {
        // Keep the legacy duplicate and its history in the catalogue, but never offer it to generation.
        var candidates = db.Skills.AsNoTracking().Where(s =>
            s.Status == PublicationStatus.Published && s.SubCategory.IsActive &&
            s.SubCategory.Category.IsActive && s.SubCategory.CategoryId == categoryId &&
            s.Slug != "paython");

        return subCategoryId is int selected
            ? candidates.Where(s => s.SubCategoryId == selected)
            : candidates;
    }
}
