using System.Data;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using SkillsSwap.Data;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed class AcademicPathGenerationService(ApplicationDbContext db, PeerSessionService locks,
    OllamaAcademicPathClient ollama, LocalExpertDocuments localDocuments, TimeProvider clock,
    IOptions<AcademicPathOptions> options)
{
    private static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(30);
    private IQueryable<AcademicPathGeneration> Generations => db.Set<AcademicPathGeneration>();
    public bool Enabled => options.Value.Enabled;
    public bool AcceptanceEnabled => Enabled && options.Value.AcceptanceEnabled;

    public async Task<AcademicSetup> SetupAsync(AcademicPathInput input, string lang, string? error, CancellationToken ct)
    {
        var ar = lang == "ar";
        var categories = await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.NameEn)
            .Select(x => new AcademicOption(x.Id, ar ? x.NameAr : x.NameEn, 0, x.Slug)).ToListAsync(ct);
        var subs = await db.SubCategories.AsNoTracking().Where(x => x.IsActive && x.Category.IsActive).OrderBy(x => x.NameEn)
            .Select(x => new AcademicOption(x.Id, ar ? x.NameAr : x.NameEn, x.CategoryId)).ToListAsync(ct);
        var known = await db.Skills.AsNoTracking().Where(x => x.Status == PublicationStatus.Published &&
                x.SubCategory.IsActive && x.SubCategory.Category.IsActive && x.Slug != "paython").OrderBy(x => x.NameEn)
            .Select(x => new AcademicOption(x.Id, ar ? x.NameAr : x.NameEn, x.SubCategory.CategoryId)).ToListAsync(ct);
        return new(input, Enabled, lang, categories, subs, known, error);
    }

    public async Task<(Guid? Id, string? Error)> GenerateAsync(Guid user, AcademicPathInput input, string lang, CancellationToken ct)
    {
        if (!Enabled) return (null, "disabled");
        if (!await db.Categories.AnyAsync(x => x.Id == input.CategoryId && x.IsActive, ct) ||
            (input.SubCategoryId is int sub && !await db.SubCategories.AnyAsync(
                x => x.Id == sub && x.CategoryId == input.CategoryId && x.IsActive, ct)))
            return (null, "scope");

        input.Goal = input.Goal?.Trim();
        if (input.Goal is { Length: > 0 } goal)
        {
            var scopeNames = input.SubCategoryId is int selected
                ? await db.SubCategories.Where(s => s.Id == selected).Select(s => new { s.NameEn, s.NameAr }).SingleAsync(ct)
                : await db.Categories.Where(c => c.Id == input.CategoryId).Select(c => new { c.NameEn, c.NameAr }).SingleAsync(ct);
            if ((!string.IsNullOrWhiteSpace(scopeNames.NameEn) &&
                 goal.Contains($"not interested in {scopeNames.NameEn}", StringComparison.OrdinalIgnoreCase)) ||
                (!string.IsNullOrWhiteSpace(scopeNames.NameAr) &&
                 goal.Contains($"لا أريد تعلم {scopeNames.NameAr}", StringComparison.Ordinal)))
                return (null, "unsupported");
        }
        input.KnownSkillIds = input.KnownSkillIds.Distinct().ToArray();
        if (input.KnownSkillIds.Length > 0 && await db.Skills.CountAsync(s => input.KnownSkillIds.Contains(s.Id) &&
                s.Status == PublicationStatus.Published && s.SubCategory.IsActive && s.SubCategory.Category.IsActive &&
                s.Slug != "paython", ct) != input.KnownSkillIds.Length)
            return (null, "input");

        var catalogue = await CandidatesAsync(user, input, lang, ct);
        if (catalogue.Count(s => s.Tier == AccessTier.Free) < 2) return (null, "coverage");
        var (rules, known) = await ResolveRulesAsync(catalogue, input, lang, ct);
        var knownSet = known.ToHashSet();
        var plans = AcademicPrerequisites.Plan(catalogue.Select(s => s.Id).ToHashSet(), knownSet, rules);
        var blocked = plans.Where(p => p.OrderedAlternatives.Count == 0).Select(p => p.SkillId).ToHashSet();
        catalogue = catalogue.Where(s => !knownSet.Contains(s.Id) && !blocked.Contains(s.Id)).ToList();
        if (catalogue.Count(s => s.Tier == AccessTier.Free) < 2) return (null, "planning-coverage");

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        if (!await locks.LockAsync($"SkillSwap:AcademicGeneration:{user:D}", ct)) return (null, "busy");
        var (today, todayEnd) = JordanTime.DayBoundsUtc(clock.GetUtcNow().UtcDateTime);
        if (await Generations.CountAsync(x => x.UserId == user && x.GeneratedAtUtc >= today &&
                x.GeneratedAtUtc < todayEnd, ct) >= options.Value.DailyLimit)
            return (null, "quota");
        if (!await locks.LockAsync("SkillSwap:AcademicGeneration:Model", ct)) return (null, "busy");

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.Value.TimeoutSeconds));
        AcademicModelResult? model;
        string? issue;
        try
        {
            model = await ollama.GenerateAsync(input, lang, catalogue, timeout.Token, rules, plans);
            if (model?.UnsupportedGoal == true) return (null, "unsupported");
            issue = OutputIssue(model, catalogue, lang, rules, known);
            if (issue is not null)
                model = await ollama.GenerateAsync(input, lang, catalogue, timeout.Token, rules, plans, issue);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return (null, "timeout"); }
        catch (AcademicModelBusyException) { return (null, "busy"); }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException) { return (null, "unavailable"); }
        catch (JsonException) { return (null, "invalid"); }

        if (model?.UnsupportedGoal == true) return (null, "unsupported");
        if (!ValidOutput(model, catalogue, lang)) return (null, "invalid");
        if (AcademicPrerequisites.ValidateSequence(model!.Stages.Select(s => s.SkillId), known, rules) is not null)
            return (null, "prerequisites");
        var current = await CandidatesAsync(user, input, lang, ct);
        var (currentRules, currentKnown) = await ResolveRulesAsync(current, input, lang, ct);
        if (OutputIssue(model, current, lang, currentRules, currentKnown) is not null) return (null, "changed");

        var now = clock.GetUtcNow().UtcDateTime;
        var (date, dateEnd) = JordanTime.DayBoundsUtc(now);
        // A slow request can cross UTC midnight. Charge only the day on which a valid preview is saved.
        if (date != today && await Generations.CountAsync(x => x.UserId == user && x.GeneratedAtUtc >= date &&
                x.GeneratedAtUtc < dateEnd, ct) >= options.Value.DailyLimit)
            return (null, "quota");

        var expired = now - PreviewLifetime;
        await Generations.Where(x => x.GeneratedAtUtc <= expired && x.Payload != null)
            .ExecuteUpdateAsync(set => set.SetProperty(x => x.Payload, (string?)null), ct);
        await Generations.Where(x => x.GeneratedAtUtc < date.AddDays(-1)).ExecuteDeleteAsync(ct);
        var record = new AcademicPathGeneration { Id = Guid.NewGuid(), UserId = user, GeneratedAtUtc = now,
            Payload = JsonSerializer.Serialize(new AcademicPreviewData(input, lang, model!, SkillBoundOutcomes: true)) };
        db.Add(record);
        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return (record.Id, null);
    }

    public async Task<AcademicPreviewPage?> PreviewAsync(Guid user, Guid id, CancellationToken ct)
    {
        var preview = await ReadPreviewAsync(user, id, ct);
        if (preview is null || !AcceptanceEnabled) return preview;
        return preview with
        {
            CanAccept = true,
            ActivePathId = await ActivePathIdAsync(user, ct),
            AcceptedPathId = await OwnedPaths(user).Where(p => p.SourcePreviewId == id)
                .Select(p => (long?)p.Id).SingleOrDefaultAsync(ct)
        };
    }

    private async Task<AcademicPreviewPage?> ReadPreviewAsync(Guid user, Guid id, CancellationToken ct)
    {
        if (!Enabled) return null;
        var cutoff = clock.GetUtcNow().UtcDateTime - PreviewLifetime;
        var json = await Generations.AsNoTracking().Where(x => x.Id == id && x.UserId == user &&
            x.GeneratedAtUtc > cutoff).Select(x => x.Payload).SingleOrDefaultAsync(ct);
        if (json is null) return null;
        AcademicPreviewData? data;
        try { data = JsonSerializer.Deserialize<AcademicPreviewData>(json); }
        catch (JsonException) { return null; }
        if (data is not { Input: not null, SkillBoundOutcomes: true }) return null;
        var current = await CandidatesAsync(user, data.Input, data.Lang, ct);
        var (rules, known) = await ResolveRulesAsync(current, data.Input, data.Lang, ct);
        if (OutputIssue(data.Path, current, data.Lang, rules, known) is not null) return null;
        var readiness = rules.ToDictionary(r => r.SkillId, r => r.Readiness);
        var candidates = current.ToDictionary(s => s.Id);
        var ids = data.Path.Stages.Select(s => s.SkillId).ToArray();
        var slugs = await db.Skills.AsNoTracking().Where(s => ids.Contains(s.Id)).ToDictionaryAsync(s => s.Id, s => s.Slug, ct);
        return new(id, data, data.Path.Stages.Select(step =>
        {
            var skill = candidates[step.SkillId];
            return new AcademicPreviewStage(skill.Id, skill.Name, slugs[skill.Id], skill.Tier, skill.Teachers, skill.Experts, step.Outcome,
                readiness.GetValueOrDefault(skill.Id));
        }).ToList());
    }

    private async Task<(IReadOnlyList<ResolvedAcademicRule> Rules, int[] Known)> ResolveRulesAsync(
        IReadOnlyList<AcademicCandidate> candidates, AcademicPathInput input, string lang, CancellationToken ct)
    {
        var published = await db.Skills.AsNoTracking().Where(s => s.Status == PublicationStatus.Published &&
                s.SubCategory.IsActive && s.SubCategory.Category.IsActive && s.Slug != "paython")
            .ToDictionaryAsync(s => s.Slug, s => s.Id, StringComparer.OrdinalIgnoreCase, ct);
        return (AcademicPrerequisites.Resolve(published, candidates.Select(s => s.Id).ToHashSet(), lang),
            (input.KnownSkillIds ?? []).Where(id => published.Values.Contains(id)).ToArray());
    }

    private static string? OutputIssue(AcademicModelResult? model, IReadOnlyList<AcademicCandidate> catalogue,
        string lang, IReadOnlyList<ResolvedAcademicRule> rules, IEnumerable<int> known)
    {
        if (model?.Stages is { } stages && stages.Any(stage => stage is not null && known.Contains(stage.SkillId)))
            return "Known skills already satisfy prerequisites. Do not return any known ID as a stage.";
        if (!ValidOutput(model, catalogue, lang))
            return "Return 2–6 distinct IDs from this scope, with exactly two Free IDs first and valid title and outcomes.";
        return AcademicPrerequisites.ValidateSequence(model!.Stages.Select(s => s.SkillId), known, rules);
    }

    public Task<long?> ActivePathIdAsync(Guid user, CancellationToken ct) => OwnedPaths(user)
        .Where(p => p.Status == CareerPathStatus.Active).Select(p => (long?)p.Id).SingleOrDefaultAsync(ct);

    public async Task<(long? PathId, string? Error)> AcceptAsync(Guid user, Guid previewId, long? expectedActiveId,
        bool confirmReplacement, CancellationToken ct)
    {
        if (!AcceptanceEnabled) return (null, "disabled");
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await locks.LockAsync($"SkillSwap:AcademicGeneration:{user:D}", ct)) return (null, "busy");
            var preview = await ReadPreviewAsync(user, previewId, ct);
            if (preview is null) return (null, "missing");
            if (await OwnedPaths(user).AnyAsync(p => p.SourcePreviewId == previewId, ct)) return (null, "accepted");

            var active = await db.CareerPaths.SingleOrDefaultAsync(
                p => p.UserId == user && p.Status == CareerPathStatus.Active, ct);
            if (active?.Id != expectedActiveId || (active is not null && !confirmReplacement)) return (null, "replacement");

            var input = preview.Data.Input;
            if (!Validator.TryValidateObject(input, new ValidationContext(input), null, validateAllProperties: true) ||
                input.Level is not SkillLevel level || !Enum.IsDefined(level) || input.WeeklyHours is not int weeklyHours)
                return (null, "missing");
            var now = clock.GetUtcNow().UtcDateTime;
            if (!await Generations.AnyAsync(g => g.Id == previewId && g.UserId == user &&
                g.Payload != null && g.GeneratedAtUtc > now - PreviewLifetime, ct)) return (null, "missing");
            if (active is not null)
            {
                active.Status = CareerPathStatus.Archived;
                active.ArchivedAtUtc = now;
                await db.SaveChangesAsync(ct);
            }

            var stagesBySkillId = preview.Stages.ToDictionary(stage => stage.SkillId);
            var path = new CareerPath
            {
                UserId = user, SourcePreviewId = previewId, Title = preview.Data.Path.Title, Goal = input.Goal ?? "",
                CurrentLevel = level.ToString(), WeeklyHours = weeklyHours, GeneratedByAi = true,
                Status = CareerPathStatus.Active, CreatedAtUtc = now,
                CataloguePreferencesJson = JsonSerializer.Serialize(new { input.CategoryId, input.SubCategoryId, input.KnownSkillIds, preview.Data.Lang }),
                Steps = preview.Data.Path.Stages.Select((stage, index) => new CareerPathStep
                {
                    Order = index + 1, SkillId = stage.SkillId, Title = stagesBySkillId[stage.SkillId].Name,
                    LearningOutcome = stage.Outcome, RequiredTier = stagesBySkillId[stage.SkillId].Tier,
                    ProgressStatus = index == 0 ? ProgressStatus.Available : ProgressStatus.Locked
                }).ToList()
            };
            db.CareerPaths.Add(path);
            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (path.Id, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 2601 or 2627 or 1205 })
        {
            return (null, "busy");
        }
        catch (SqlException ex) when (ex.Number == 1205)
        {
            return (null, "busy");
        }
    }

    private IQueryable<CareerPath> OwnedPaths(Guid user) => db.CareerPaths.AsNoTracking().Where(p => p.UserId == user);

    public async Task<AcademicPathHistory?> SavedAsync(Guid user, long? id, long? before, CancellationToken ct)
    {
        var paths = OwnedPaths(user);
        var path = await ReadSavedPathAsync(paths.Where(p => id == null
                ? p.Status == CareerPathStatus.Active
                : p.Id == id && (p.Status == CareerPathStatus.Active || p.Status == CareerPathStatus.Archived || p.Status == CareerPathStatus.Completed)), ct);
        if (id.HasValue && path is null) return null;
        var archived = await paths.Where(p => (p.Status == CareerPathStatus.Archived || p.Status == CareerPathStatus.Completed) && (before == null || p.Id < before))
            .OrderByDescending(p => p.Id).Take(21)
            .Select(p => new AcademicSavedPathSummary(p.Id, p.Title ?? p.Goal, p.CreatedAtUtc, p.ArchivedAtUtc,
                p.Status, p.Status == CareerPathStatus.Completed ? p.Steps.Max(s => s.CompletedAtUtc) : null)).ToListAsync(ct);
        return new(path, archived.Take(20).ToList(), archived.Count > 20 ? archived[19].Id : null);
    }

    private static Task<AcademicSavedPath?> ReadSavedPathAsync(IQueryable<CareerPath> paths, CancellationToken ct) =>
        paths.Select(p => new AcademicSavedPath(
            new(p.Id, p.Title ?? p.Goal, p.CreatedAtUtc, p.ArchivedAtUtc), p.Status, p.CurrentLevel, p.WeeklyHours,
            p.Steps.OrderBy(s => s.Order).Select(s => new AcademicSavedStage(s.Id, s.Order, s.Title, s.LearningOutcome,
                s.RequiredTier, s.Skill.Status == PublicationStatus.Published && s.Skill.SubCategory.IsActive &&
                    s.Skill.SubCategory.Category.IsActive ? s.Skill.Slug : null, s.Skill.AccessTier, s.ProgressStatus,
                s.CompletedAtUtc)).ToList(), p.Goal, p.CataloguePreferencesJson)).SingleOrDefaultAsync(ct);

    public async Task<AcademicTimeline> TimelineAsync(Guid user, string lang, CancellationToken ct, long? completedId = null)
    {
        if (!AcceptanceEnabled) return new(null, Enabled, false);
        var paths = OwnedPaths(user);
        var path = await ReadSavedPathAsync(paths.Where(p => completedId.HasValue
            ? p.Id == completedId && p.Status == CareerPathStatus.Completed
            : p.Status == CareerPathStatus.Active), ct);
        if (path is null && !completedId.HasValue)
            path = await ReadSavedPathAsync(paths.Where(p => p.Status == CareerPathStatus.Completed)
                .OrderByDescending(p => p.Steps.Max(s => s.CompletedAtUtc)).ThenByDescending(p => p.Id).Take(1), ct);
        if (path is null) return new(null, Enabled, true);

        var hasPlus = await PlusEntitlement.Active(db, clock.GetUtcNow().UtcDateTime).AnyAsync(s => s.UserId == user, ct);
        if (path.CataloguePreferencesJson is not { } json) return new(path, Enabled, true, hasPlus);

        SavedCataloguePreferences? preferences;
        try { preferences = JsonSerializer.Deserialize<SavedCataloguePreferences>(json); }
        catch (JsonException) { preferences = null; }
        if (preferences is null) return new(path, Enabled, true, hasPlus);
        var ar = lang == "ar";
        var category = await db.Categories.AsNoTracking().Where(c => c.Id == preferences.CategoryId)
            .Select(c => ar ? c.NameAr : c.NameEn).SingleOrDefaultAsync(ct);
        var subCategory = preferences.SubCategoryId is int sub
            ? await db.SubCategories.AsNoTracking().Where(c => c.Id == sub && c.CategoryId == preferences.CategoryId)
                .Select(c => ar ? c.NameAr : c.NameEn).SingleOrDefaultAsync(ct)
            : null;
        var known = preferences.KnownSkillIds is { Length: > 0 } ids
            ? await db.Skills.AsNoTracking().Where(s => ids.Contains(s.Id))
                .Select(s => ar ? s.NameAr : s.NameEn).OrderBy(s => s).ToListAsync(ct)
            : [];
        return new(path, Enabled, true, hasPlus, category, subCategory, known);
    }

    public async Task<(string? Slug, bool RequiresPlus)> StartStageAsync(Guid user, long stageId, CancellationToken ct)
    {
        if (!AcceptanceEnabled) return (null, false);
        var stage = await db.CareerPathSteps.AsNoTracking().Where(s =>
                s.Id == stageId && s.CareerPath.UserId == user && s.CareerPath.Status == CareerPathStatus.Active &&
                (s.ProgressStatus == ProgressStatus.Available || s.ProgressStatus == ProgressStatus.InProgress) &&
                s.Skill.Status == PublicationStatus.Published && s.Skill.SubCategory.IsActive && s.Skill.SubCategory.Category.IsActive)
            .Select(s => new { s.Skill.Slug, s.Skill.AccessTier }).SingleOrDefaultAsync(ct);
        if (stage is null) return (null, false);
        return (stage.Slug, stage.AccessTier != AccessTier.Free &&
            !await PlusEntitlement.Active(db, clock.GetUtcNow().UtcDateTime).AnyAsync(s => s.UserId == user, ct));
    }

    public async Task<(long? CompletedPathId, bool Changed, string? Error)> CompleteStageAsync(
        Guid user, long stageId, CancellationToken ct)
    {
        if (!AcceptanceEnabled) return (null, false, "missing");
        try
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            if (!await locks.LockAsync($"SkillSwap:AcademicGeneration:{user:D}", ct)) return (null, false, "busy");

            var path = await db.CareerPaths.Include(p => p.Steps.OrderBy(s => s.Order))
                .SingleOrDefaultAsync(p => p.UserId == user && p.Steps.Any(s => s.Id == stageId), ct);
            if (path is null || path.Status is not (CareerPathStatus.Active or CareerPathStatus.Completed))
                return (null, false, "missing");

            var stage = path.Steps.Single(s => s.Id == stageId);
            if (stage.ProgressStatus == ProgressStatus.Completed)
                return (path.Status == CareerPathStatus.Completed ? path.Id : null, false, null);

            var remaining = path.Steps.Where(s => s.ProgressStatus != ProgressStatus.Completed).OrderBy(s => s.Order).ToList();
            if (path.Status != CareerPathStatus.Active ||
                stage.ProgressStatus is not (ProgressStatus.Available or ProgressStatus.InProgress) ||
                remaining[0].Id != stageId)
                return (null, false, "order");

            var skill = await db.Skills.AsNoTracking().Where(s => s.Id == stage.SkillId &&
                s.Status == PublicationStatus.Published && s.SubCategory.IsActive && s.SubCategory.Category.IsActive)
                .Select(s => new { s.AccessTier }).SingleOrDefaultAsync(ct);
            if (skill is null) return (null, false, "unavailable");

            var now = clock.GetUtcNow().UtcDateTime;
            if (skill.AccessTier != AccessTier.Free &&
                !await PlusEntitlement.Active(db, now).AnyAsync(s => s.UserId == user, ct))
                return (null, false, "plus");

            stage.ProgressStatus = ProgressStatus.Completed;
            stage.CompletedAtUtc = now;
            var next = remaining.Skip(1).FirstOrDefault();
            if (next is null)
                path.Status = CareerPathStatus.Completed;
            else if (next.ProgressStatus == ProgressStatus.Locked)
                next.ProgressStatus = ProgressStatus.Available;

            await db.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            return (next is null ? path.Id : null, true, null);
        }
        catch (DbUpdateException ex) when (ex.InnerException is SqlException { Number: 1205 })
        {
            return (null, false, "busy");
        }
        catch (SqlException ex) when (ex.Number == 1205)
        {
            return (null, false, "busy");
        }
    }

    private sealed record SavedCataloguePreferences(int CategoryId, int? SubCategoryId, int[]? KnownSkillIds);

    private Task<List<AcademicCandidate>> CandidatesAsync(Guid user, AcademicPathInput input, string lang, CancellationToken ct)
    {
        var ar = lang == "ar";
        var teaching = db.UserSkills.Where(x => x.Intent == SkillIntent.Teach && x.UserId != user &&
            x.User.Status == AccountStatus.Active && x.User.EmailConfirmed && x.User.IsProfileComplete &&
            db.UserRoles.Any(r => r.UserId == x.UserId && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "MEMBER")) &&
            !db.UserRoles.Any(r => r.UserId == x.UserId && db.Roles.Any(role => role.Id == r.RoleId && role.NormalizedName == "ADMIN")));
        var experts = ExpertEligibilityService.Eligible(db, clock.GetUtcNow().UtcDateTime, localDocuments.IsAvailable);
        var candidates = AcademicPathCatalogue.Candidates(db, input.CategoryId, input.SubCategoryId);
        var goal = input.Goal ?? "";
        var mentionsArabic = goal.Contains("Arabic", StringComparison.OrdinalIgnoreCase) ||
            goal.Contains("العربي", StringComparison.Ordinal);
        var explicitlyExcludesArabic = goal.Contains("دون دراسة اللغة العربية", StringComparison.Ordinal) ||
            goal.Contains("without studying Arabic", StringComparison.OrdinalIgnoreCase);
        var targetsIelts = Regex.IsMatch(goal,
            @"\b(?:(?:prepare|study|practice)\s+for\s+(?:the\s+)?IELTS|IELTS\s+(?:preparation|exam|test))\b|(?:اختبار|امتحان)\s+(?:ال)?[آا]يلتس",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        // Ordinary mentions of a language can describe a resource, audience, or bilingual goal.
        if (input.SubCategoryId.HasValue && targetsIelts && (!mentionsArabic || explicitlyExcludesArabic))
            candidates = candidates.Where(s => s.SubCategory.Slug != "languages" ||
                (s.Slug != "arabic-for-non-native" && s.Slug != "practical-arabic-conversation"));

        return candidates
            .OrderBy(s => s.Id).Select(s => new AcademicCandidate(s.Id, ar ? s.NameAr : s.NameEn,
                s.Description.Length > 240 ? s.Description.Substring(0, 240) : s.Description, s.Level, s.AccessTier,
                teaching.Where(t => t.SkillId == s.Id).Select(t => t.UserId).Distinct().Count(),
                experts.Where(e => e.SkillId == s.Id && e.UserId != user).Select(e => e.UserId).Distinct().Count(), s.NameEn)).ToListAsync(ct);
    }

    public static bool ValidOutput(AcademicModelResult? output, IReadOnlyList<AcademicCandidate> catalogue, string lang)
    {
        if (output?.Stages is not { Count: >= 2 and <= 6 } steps || output.UnsupportedGoal || !TextValid(output.Title, 3, 100, lang))
            return false;
        var skills = catalogue.ToDictionary(x => x.Id);
        var seen = new HashSet<int>();
        for (var i = 0; i < steps.Count; i++)
        {
            var step = steps[i];
            if (step is null || !skills.TryGetValue(step.SkillId, out var skill) || !seen.Add(step.SkillId) ||
                (i < 2 && skill.Tier != AccessTier.Free) || !TextValid(step.Outcome, 10, 320, lang)) return false;
        }
        return true;
    }

    private static bool TextValid(string? value, int min, int max, string lang) =>
        value is not null && value.Length <= max && value.Trim().Length >= min && !value.Any(char.IsControl) &&
        value.Any(char.IsLetterOrDigit) && !Regex.IsMatch(value,
            @"`|\*\*|__|~~|!?\[[^\]]+\]\s*\(|^\s*(?:[-+*>#]\s+|\d+[.)]\s+)|<\/?[a-zA-Z][^>]*>|(?<!\w)(?:\*[^*]+\*|_[^_]+_)(?!\w)") &&
        (lang != "ar" || value.Any(c => c is >= '\u0621' and <= '\u064A'));
}
