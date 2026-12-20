using System.Globalization;
using System.Linq.Expressions;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Models;

namespace SkillsSwap.Services;

public sealed record ChatbotTextContext(
    string? Category = null, string? Subcategory = null, string[]? Listed = null,
    string? ListKind = null, int Page = 0, string[]? SkillSlugs = null, string? Topic = null);

public sealed partial class ChatbotPlatformKnowledge
{
    private const int TextPageSize = 8;
    private const int TextCandidateLimit = 120;

    internal const string TextNudges = """
        After a peer request is accepted, use the existing request/session pages to propose, confirm,
        reschedule or cancel when eligible. A learner can review an eligible completed session once.
        Session completion is separate from attendance. Existing confirmed commitments and historical
        conversations can have different access than starting a new booking. Expert cancellation,
        credit restoration and disputes have eligibility and time windows; direct users to Sessions.
        Google sign-in and Passkeys depend on deployment configuration. Do not ask for recovery codes,
        login details or private documents. Contact Us is reached from the footer and goes into the
        administrator inbox. It does not send an email to the recipient. Handle unknown details honestly.
        For Academic Path, Help, contact, registration, discovery and subscription links, choose only
        keys actually provided for the current viewer. Do not invent prerequisites as catalogue fields;
        present suggested prerequisites as learning advice based on available skills.
        """;

    public async Task<ChatbotGrounding> ForTextAsync(HttpRequest request, ChatbotRequest question, string language,
        CancellationToken ct)
    {
        var viewer = await ViewerAsync(request.HttpContext.User, ct);
        var links = Links(viewer);
        var cards = new Dictionary<string, ChatbotSkillCard>();
        if (viewer == ChatbotViewer.Restricted)
            return new(viewer, "", null, cards, []);

        var query = question.Message!;
        var ar = language == "ar";
        var context = question.Context;
        var topic = NormalizeText(query);
        var count = CountQuestion().IsMatch(topic);
        var asksPlan = PlanQuestion().IsMatch(topic) || PersonalPlanQuestion().IsMatch(topic);
        var asksPersonal = PersonalPlanQuestion().IsMatch(topic);
        var asksSkill = BrowseIntent().IsMatch(topic) || SkillQuestion().IsMatch(topic);
        var asksPath = PathQuestion().IsMatch(topic);
        var asksSubcategories = SubcategoryQuestion().IsMatch(topic);
        var asksCategories = !asksSubcategories && CategoryQuestion().IsMatch(topic);
        var follows = FollowUpQuestion().IsMatch(topic);
        var more = MoreQuestion().IsMatch(topic);
        var ordinal = ReadOrdinal(topic);
        var planFollowUp = context?.Topic == "plans" && follows && !asksSkill && !asksCategories && !asksPath;
        var plan = asksPlan || planFollowUp ? await PlanAsync(ct) : null;
        var groupsRelevant = asksCategories || asksSubcategories || asksSkill || asksPath || ordinal > 0 ||
            context is { Category: not null } && follows || more || NamedGroupQuestion().IsMatch(topic);
        var groups = groupsRelevant ? await TextGroupsAsync(ct) : null;
        var candidates = db.Skills.AsNoTracking().Where(x => x.Status == PublicationStatus.Published &&
            x.SubCategory.IsActive && x.SubCategory.Category.IsActive);

        if (asksPersonal)
        {
            var personal = await PersonalMembershipAsync(request, viewer, ar, ct);
            return new(viewer, "", plan, cards, links) { Direct = personal with { LocalOnly = true } };
        }

        if (groupsRelevant && groups is null)
        {
            var unavailable = ar ? "تعذّر التحقق من دليل المهارات حاليًا. جرّب مرة أخرى أو افتح صفحة المهارات."
                : "I couldn't verify the catalogue right now. Try again or open Browse Skills.";
            return new(viewer, "", null, cards, links)
            {
                Direct = new(unavailable, ["catalogue"], Notice: "data-unavailable")
            };
        }

        var category = groups?.Categories.OrderByDescending(x => NormalizeText(x.English).Length)
            .FirstOrDefault(x => NameIn(topic, x));
        var subcategory = groups?.Subcategories.OrderByDescending(x => NormalizeText(x.English).Length)
            .FirstOrDefault(x => NameIn(topic, x));
        if (ordinal > 0 && context?.Listed is { } listed && ordinal <= listed.Length)
        {
            var selection = listed[ordinal - 1];
            if (context.ListKind == "category") category = groups?.Categories.FirstOrDefault(x => x.Slug == selection);
            if (context.ListKind == "subcategory") subcategory = groups?.Subcategories.FirstOrDefault(x => x.Slug == selection);
        }
        var hasExplicitGroup = category is not null || subcategory is not null;
        if (subcategory is null && category is null && !asksCategories && (follows || asksSubcategories || more))
        {
            subcategory = groups?.Subcategories.FirstOrDefault(x => x.Slug == context?.Subcategory);
            category = groups?.Categories.FirstOrDefault(x => x.Slug == context?.Category);
        }
        if (subcategory is not null)
            category = groups?.Categories.FirstOrDefault(x => x.Slug == subcategory.Parent);
        if (subcategory is not null) candidates = candidates.Where(x => x.SubCategory.Slug == subcategory.Slug);
        else if (category is not null) candidates = candidates.Where(x => x.SubCategory.Category.Slug == category.Slug);

        var freshContext = new ChatbotTextContext(category?.Slug, subcategory?.Slug, Topic: "catalogue");
        var returnsGroups = asksCategories && (!hasExplicitGroup || count) ||
            asksSubcategories || ordinal > 0 && hasExplicitGroup && !asksSkill ||
            more && context?.ListKind is "category" or "subcategory";
        if (returnsGroups && groups is not null)
        {
            var sub = asksSubcategories || hasExplicitGroup && !count || more && context?.ListKind == "subcategory";
            if (asksCategories && !asksSubcategories && count) sub = false;
            var kind = sub ? "subcategory" : "category";
            var items = sub ? groups.Subcategories.Where(x => category is null || x.Parent == category.Slug).ToArray()
                : groups.Categories;
            var parentSlug = category?.Slug;
            var total = await ReadAsync<int?>(async token => sub
                ? await db.SubCategories.AsNoTracking().CountAsync(x => x.IsActive && x.Category.IsActive &&
                    (parentSlug == null || x.Category.Slug == parentSlug), token)
                : await db.Categories.AsNoTracking().CountAsync(x => x.IsActive, token), null, ct);
            var page = more && context?.ListKind == kind && context.Category == category?.Slug
                ? Math.Clamp(context.Page + 1, 0, 999) : 0;
            // A separate page query keeps the displayed list authoritative even beyond the naming index.
            if (!count && total.HasValue)
            {
                items = await GroupPageAsync(sub, category?.Slug, page, ct) ?? [];
                if (items.Length == 0 && page * TextPageSize < total.Value)
                    total = null;
            }
            var title = sub ? ar ? "التصنيفات الفرعية" : "Subcategories" : ar ? "التصنيفات" : "Categories";
            var entries = count || !total.HasValue ? [] : items.Take(TextPageSize).Select(x =>
                new ChatbotCatalogueLink(DisplayGroup(x, ar), x.Slug, sub)).ToArray();
            var summary = CatalogueSummary(title, total, page, entries.Length, count, ar);
            return new(viewer, "", null, cards, links)
            {
                Direct = new(summary, ["catalogue"], Categories: entries,
                    Context: freshContext with { ListKind = kind, Page = page, Listed = entries.Select(x => x.Slug).ToArray() },
                    Notice: total is null ? "data-unavailable" : null)
            };
        }

        if (count && asksSkill && !asksPlan && !asksPath)
        {
            var scopeTerms = Tokens(query).Except(CountStopWords).Where(x => x.Length >= 3).Take(6).ToArray();
            var namedSearch = !hasExplicitGroup && category is null && subcategory is null && scopeTerms.Length > 0;
            if (namedSearch)
                candidates = candidates.Where(MatchKeywords(scopeTerms, includeDescription: true));
            var total = await ReadAsync<int?>(async token => await candidates.CountAsync(token), null, ct);
            var label = namedSearch ? ar ? "المهارات المنشورة المطابقة للبحث" : "Published skills matching the search"
                : ar ? "المهارات المنشورة" : "Published skills";
            if (subcategory is not null) label += $" — {DisplayGroup(subcategory, ar)}";
            else if (category is not null) label += $" — {DisplayGroup(category, ar)}";
            return new(viewer, "", null, cards, links)
            {
                Direct = new(CatalogueSummary(label, total, 0, 0, true, ar), ["catalogue"], Context: freshContext,
                    Notice: total is null ? "data-unavailable" : null)
            };
        }

        var history = (question.History ?? []).Reverse().Select(turn => turn?.Text).OfType<string>().ToArray();
        var scopeSelected = category is not null || subcategory is not null;
        var matchSkills = !asksPlan && !planFollowUp && (!NonCatalogueWorkflow().IsMatch(topic) || asksSkill || asksPath);
        var skillPage = more && context?.ListKind == "skills" ? Math.Clamp(context.Page + 1, 0, 999) : 0;
        var skillSlugs = (context?.SkillSlugs ?? []).Where(x => x.Length <= 120 && RouteSlug().IsMatch(x)).ToArray();
        var pageSkills = matchSkills && (scopeSelected && asksSkill || more && context?.ListKind == "skills") &&
            (ordinal == 0 && !BeginnerQuestion().IsMatch(topic));
        var catalogue = matchSkills
            ? await TextSkillRowsAsync(candidates, query, history, skillSlugs, pageSkills, skillPage, ct)
            : new TextSkillRows([], true, false);
        var rows = catalogue.Rows;
        var displayRows = pageSkills ? rows : SelectSkills(rows, query, history, allowSample: !asksCategories && !asksSubcategories);
        if (!pageSkills && BeginnerQuestion().IsMatch(topic) && scopeSelected)
            displayRows = rows.OrderBy(row => row.Level).Take(TextPageSize).ToArray();
        if (!pageSkills && asksSkill && displayRows.Length == 0)
        {
            var words = Tokens(query).Where(word => word.Length >= 5).Take(8).ToArray();
            displayRows = rows.Where(row => Tokens($"{row.English} {row.Arabic}").Any(name =>
                words.Any(word => OneEditAway(word, name)))).Take(3).ToArray();
        }
        if (!pageSkills && follows && !asksSkill && skillSlugs.Length > 0 && displayRows.Length == 0)
            displayRows = rows.Where(x => skillSlugs.Contains(x.Slug)).Take(TextPageSize).ToArray();

        foreach (var row in displayRows.Take(TextPageSize))
        {
            var card = Card(row, language);
            if (ar && card.Description is { } description && !ArabicLetters().IsMatch(description))
                card = card with { Description = null };
            if (!ar && card.Description is { } englishDescription && ArabicLetters().IsMatch(englishDescription))
                card = card with { Description = null };
            cards.Add($"s{cards.Count + 1}", card);
        }

        freshContext = freshContext with
        {
            ListKind = pageSkills ? "skills" : null,
            Page = skillPage,
            SkillSlugs = cards.Values.Take(3).Select(x => x.Slug).ToArray(),
            Topic = asksPlan || planFollowUp ? "plans" : asksPath ? "path" : "catalogue"
        };
        var evidence = JsonSerializer.Serialize(new
        {
            facts = Settings(request, viewer, plan),
            boundedCatalogue = catalogue.Available ? catalogue.More ? "partial" : "retrieved" : "unavailable",
            category = category is null ? null : DisplayGroup(category, ar),
            subcategory = subcategory is null ? null : DisplayGroup(subcategory, ar),
            skills = cards.Select(pair =>
            {
                var row = displayRows.First(x => x.Slug == pair.Value.Slug);
                return new
                {
                    key = pair.Key, pair.Value.Name, pair.Value.Category,
                    subcategoryEn = SafeFact(row.SubcategoryEnglish, 80), subcategoryAr = SafeFact(row.SubcategoryArabic, 80),
                    descriptionForTranslation = SafeFact(row.Description, 240), pair.Value.Level, pair.Value.RequiresPlus
                };
            }),
            links
        }, Json);

        ChatbotResult? fallback = null;
        if (asksPlan || planFollowUp)
            fallback = new(ar ? (plan is null ? "تعذّر التحقق من عرض Plus الحالي. راجع صفحة الاشتراكات."
                    : "هذه مقارنة مبنية على عرض الاشتراك الحالي. Basic مجاني ويشمل المهارات المجانية والتعلّم مع الشركاء.")
                : (plan is null ? "I couldn't verify the current Plus offer. Check the pricing page."
                    : "Here is the current offer. Basic is free and includes Free-tier skills and peer learning."),
                ["plans"], Plan: plan, Context: freshContext);
        else if (asksSkill || scopeSelected || asksPath || cards.Count > 0)
        {
            var summary = !catalogue.Available
                ? ar ? "تعذّر التحقق من دليل المهارات حاليًا." : "The skill catalogue could not be verified right now."
                : cards.Count == 0
                    ? ar ? "ما لقيت نتيجة مؤكدة لهالسؤال. جرّب اسم مهارة أو مجال أقرب." : "I couldn't verify a match. Try another skill or topic."
                    : ar ? "هاي أمثلة مطابقة من المهارات المنشورة." : "Here are matching examples from the published catalogue.";
            fallback = new(summary, asksPath && links.Contains("path") ? ["path", "catalogue"] : ["catalogue"],
                Skills: cards.Values.Take(3).ToArray(), Context: freshContext);
        }

        if (pageSkills)
        {
            var rowsOnPage = cards.Values.ToArray();
            var text = !catalogue.Available
                ? ar ? "تعذّر قراءة المهارات حاليًا." : "The skill catalogue is unavailable right now."
                : rowsOnPage.Length == 0
                    ? ar ? "ما في مهارات منشورة إضافية في هذه القائمة." : "There are no further published skills in this list."
                    : ar ? $"المهارات المنشورة، الصفحة {skillPage + 1}." : $"Published skills, page {skillPage + 1}.";
            if (catalogue.More) text += ar ? " اسأل «أظهر المزيد» للصفحة التالية." : " Ask “show more” for the next page.";
            if (catalogue.Available && !catalogue.More && rowsOnPage.Length > 0)
                text += ar ? " هذه آخر صفحة." : " This is the last page.";
            // Gemini localizes source descriptions when available; server rows, order, page state and totals remain authoritative.
            return new(viewer, evidence, null, cards, links)
            {
                Context = freshContext,
                Fallback = new(text, ["catalogue"], Skills: rowsOnPage, Context: freshContext),
                Direct = !catalogue.Available || rowsOnPage.Length == 0
                    ? new(text, ["catalogue"], Context: freshContext, Notice: catalogue.Available ? null : "data-unavailable") : null
            };
        }

        return new(viewer, evidence, plan, cards, links)
        {
            Context = freshContext, Fallback = fallback,
            AllowSkillCards = matchSkills && (asksSkill || asksPath || scopeSelected || cards.Count > 0)
        };
    }

    private async Task<ChatbotResult> PersonalMembershipAsync(HttpRequest request, ChatbotViewer viewer, bool ar,
        CancellationToken ct)
    {
        if (viewer == ChatbotViewer.Visitor)
            return new(ar ? "سجّل الدخول لتتحقق من اشتراكك ورصيدك الشخصي." : "Sign in to check your membership and personal credit balance.", ["login"]);

        if (viewer == ChatbotViewer.ProfileSetup)
            return new(ar ? "أكمل إعداد ملفك لمراجعة عضويتك." : "Complete your profile to review your membership.", ["setup"]);

        if (viewer == ChatbotViewer.Basic)
            return new(ar ? "عضويتك الحالية Basic، وما عندك أرصدة جلسات خبراء ضمن هذه العضوية."
                : "Your current membership is Basic. This membership does not include expert-session credits.", ["subscription"]);

        if (viewer != ChatbotViewer.Plus || !Guid.TryParse(request.HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier), out var member))
            return new(ar ? "تعذّر التحقق من وضع عضويتك." : "I couldn't verify your membership.", Notice: "data-unavailable");

        // Booking uses this service to read the current eligible allocation. The balance is returned to this response only.
        var slots = request.HttpContext.RequestServices?.GetService<ExpertSlotService>();
        var clock = request.HttpContext.RequestServices?.GetService<TimeProvider>() ?? TimeProvider.System;
        var credit = slots is null ? null : await ReadAsync(async token =>
            await slots.CurrentCreditAsync(member, clock.GetUtcNow(), token), null, ct);
        return new(credit is null
            ? ar ? "عضويتك Plus فعّالة. ما قدرت أتحقق من رصيد قابل للاستخدام حاليًا، راجع صفحة اشتراكك."
                : "Your Plus membership is active. I couldn't verify a usable balance; see My Subscription."
            : ar ? $"عضويتك Plus فعّالة. رصيدك المتبقي ضمن فترة الرصيد الحالية هو {credit.Allocation.Remaining:N0}."
                : $"Your Plus membership is active. Your current allocation has {credit.Allocation.Remaining:N0} credits remaining.",
            ["subscription"]);
    }

    private sealed record TextGroup(string Slug, string English, string Arabic, string? Parent = null);
    private sealed record TextGroups(TextGroup[] Categories, TextGroup[] Subcategories);
    private sealed record TextSkillRows(SkillFact[] Rows, bool Available, bool More);

    private Task<TextGroups?> TextGroupsAsync(CancellationToken ct) => ReadAsync<TextGroups?>(async token =>
    {
        var groups = await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.NameEn)
            .ThenBy(x => x.Id).Select(x => new TextGroup(x.Slug, x.NameEn, x.NameAr, null)).Take(64).ToArrayAsync(token);
        var subs = await db.SubCategories.AsNoTracking().Where(x => x.IsActive && x.Category.IsActive).OrderBy(x => x.NameEn)
            .ThenBy(x => x.Id).Select(x => new TextGroup(x.Slug, x.NameEn, x.NameAr, x.Category.Slug)).Take(160).ToArrayAsync(token);
        return new(groups.Where(PublicGroup).ToArray(), subs.Where(PublicGroup).ToArray());
    }, null, ct);

    private Task<TextGroup[]?> GroupPageAsync(bool sub, string? scope, int page, CancellationToken ct) =>
        ReadAsync<TextGroup[]?>(async token =>
        {
            var offset = page * TextPageSize;
            var rows = sub
                ? await db.SubCategories.AsNoTracking().Where(x => x.IsActive && x.Category.IsActive &&
                        (scope == null || x.Category.Slug == scope)).OrderBy(x => x.NameEn).ThenBy(x => x.Id)
                    .Skip(offset).Take(TextPageSize).Select(x => new TextGroup(x.Slug, x.NameEn, x.NameAr, x.Category.Slug)).ToArrayAsync(token)
                : await db.Categories.AsNoTracking().Where(x => x.IsActive).OrderBy(x => x.NameEn).ThenBy(x => x.Id)
                    .Skip(offset).Take(TextPageSize).Select(x => new TextGroup(x.Slug, x.NameEn, x.NameAr, null)).ToArrayAsync(token);
            return rows.Where(PublicGroup).ToArray();
        }, null, ct);

    private Task<TextSkillRows> TextSkillRowsAsync(IQueryable<Skill> skills, string question, string[] history,
        string[] slugs, bool page, int pageNumber, CancellationToken ct) => ReadAsync(async token =>
    {
        var terms = Tokens(question);
        var currentTerms = terms.Concat(Expand(terms));
        var previousTerms = history.Take(3).SelectMany(Tokens).ToHashSet();
        var keywords = currentTerms.Concat(previousTerms).Concat(Expand(previousTerms))
            .Where(word => word.Length is >= 3 and <= 40).Distinct().Take(22).ToArray();
        var limit = page ? TextPageSize : TextCandidateLimit;

        // SQL candidates prioritize direct terms. Small catalogues still get the complete bounded in-memory rank.
        var ordered = !page && keywords.Length > 0
            ? skills.OrderByDescending(x => slugs.Contains(x.Slug))
                .ThenByDescending(MatchKeywords(keywords, includeDescription: false))
                .ThenByDescending(MatchKeywords(keywords, includeDescription: true))
                .ThenBy(x => x.NameEn).ThenBy(x => x.Id)
            : skills.OrderBy(x => x.NameEn).ThenBy(x => x.Id);

        var rows = await ordered.Skip(page ? pageNumber * TextPageSize : 0).Take(limit + 1)
            .Select(x => new SkillFact(x.Slug, x.NameEn, x.NameAr, x.SubCategory.Category.NameEn, x.SubCategory.Category.NameAr,
                x.SubCategory.NameEn, x.SubCategory.NameAr, x.Description, x.Level, x.AccessTier)).ToArrayAsync(token);
        return new TextSkillRows(rows.Take(limit).Where(row => RouteSlug().IsMatch(row.Slug) &&
            SafeFact(row.English, 120) == row.English && SafeFact(row.Arabic, 120) == row.Arabic).ToArray(),
            true, rows.Length > limit);
    }, new TextSkillRows([], false, false), ct);

    // Expand the bounded list into scalar predicates that EF can translate for both SQL Server and tests.
    private static Expression<Func<Skill, bool>> MatchKeywords(string[] keywords, bool includeDescription)
    {
        var row = Expression.Parameter(typeof(Skill), "skill");
        Expression body = Expression.Constant(false);
        foreach (var word in keywords)
        {
            Expression<Func<Skill, bool>> match = includeDescription
                ? x => x.Description.ToLower().Contains(word) || x.NameEn.ToLower().Contains(word) ||
                    x.NameAr.Contains(word) || x.Slug.Contains(word)
                : x => x.NameEn.ToLower().Contains(word) || x.NameAr.Contains(word) || x.Slug.Contains(word) ||
                    x.SubCategory.NameEn.ToLower().Contains(word) || x.SubCategory.NameAr.Contains(word) ||
                    x.SubCategory.Category.NameEn.ToLower().Contains(word) || x.SubCategory.Category.NameAr.Contains(word);
            body = Expression.OrElse(body, Expression.Invoke(match, row));
        }
        return Expression.Lambda<Func<Skill, bool>>(body, row);
    }

    private static bool PublicGroup(TextGroup group) => RouteSlug().IsMatch(group.Slug) &&
        SafeFact(group.English, 80) == group.English && SafeFact(group.Arabic, 80) == group.Arabic;

    private static string DisplayGroup(TextGroup group, bool ar) =>
        ar && !string.IsNullOrWhiteSpace(group.Arabic) ? group.Arabic : group.English;

    private static bool NameIn(string topic, TextGroup group) => new[] { group.English, group.Arabic, group.Slug.Replace('-', ' ') }
        .Select(NormalizeText).Any(name => name.Length >= 3 &&
            (" " + topic + " ").Contains(" " + name + " ", StringComparison.Ordinal));

    private static string CatalogueSummary(string label, int? total, int page, int returned, bool count, bool ar)
    {
        if (!total.HasValue)
            return ar ? "تعذّر التحقق من الدليل حاليًا. جرّب مرة أخرى أو افتح صفحة المهارات."
                : "I couldn't verify the catalogue right now. Try again or open Browse Skills.";
        var number = total.Value.ToString(CultureInfo.InvariantCulture);
        if (count) return ar ? $"{label} — العدد {number}." : $"{label} — {number} total.";
        if (returned == 0) return ar ? $"{label} — لا توجد نتائج إضافية." : $"{label} — no further results.";
        var offset = page * TextPageSize;
        var summary = ar ? $"{label} — عرض {offset + 1} إلى {offset + returned} من {number}."
            : $"{label} — showing {offset + 1}–{offset + returned} of {number}.";
        return offset + TextPageSize < total.Value
            ? summary + (ar ? " اسأل «أظهر المزيد» للصفحة التالية." : " Ask “show more” for the next page.") : summary;
    }

    private static readonly string[] CountStopWords =
    [
        "available", "count", "current", "listed", "many", "number", "of", "published", "total", "today",
        "عدد", "الموجوده", "موجوده", "المنشوره", "المتاحه", "متاحه", "موجود", "عنا", "عندكم", "متاح", "منشوره", "كل"
    ];

    private static bool OneEditAway(string first, string second)
    {
        if (Math.Abs(first.Length - second.Length) > 1) return false;
        if (first.Length > second.Length) (first, second) = (second, first);
        var differs = false;
        for (int left = 0, right = 0; left < first.Length; left++, right++)
        {
            if (first[left] == second[right]) continue;
            if (differs) return false;
            differs = true;
            if (first.Length != second.Length) left--;
        }
        return true;
    }

    private static string NormalizeText(string text) => string.Join(" ", Word().Matches(
        NonSpacingMarks().Replace(text.ToLowerInvariant(), "").Replace('أ', 'ا').Replace('إ', 'ا')
            .Replace('آ', 'ا').Replace('ى', 'ي').Replace('ة', 'ه').Replace("ـ", ""))
        .Select(match => match.Value.Trim('.')).Where(word => word.Length > 0));

    private static int ReadOrdinal(string text)
    {
        string[][] ordinals = [["first", "الاول", "الاولى", "الاولي", "اول"], ["second", "الثاني", "الثانيه", "تاني", "التانيه"],
            ["third", "الثالث", "الثالثه", "تالت", "التالته"], ["fourth", "الرابع", "الرابعه"], ["fifth", "الخامس", "الخامسه"]];
        var terms = text.Split(' ').ToHashSet(StringComparer.Ordinal);
        for (var index = 0; index < ordinals.Length; index++)
            if (ordinals[index].Any(terms.Contains)) return index + 1;
        return 0;
    }

    [GeneratedRegex(@"\b(group|section|discipline)\b|المجال|مجال", RegexOptions.IgnoreCase)]
    private static partial Regex NamedGroupQuestion();
    [GeneratedRegex(@"\b(password|passwordless|passkey|google|register|sign up|login|email|logout|contact|support|pdf|jitsi)\b|كلمه المرور|باسورد|تسجيل|جوجل|غوغل|ايميل|تواصل|مرفق|جيتسي", RegexOptions.IgnoreCase)]
    private static partial Regex NonCatalogueWorkflow();
    [GeneratedRegex(@"\p{IsArabic}", RegexOptions.CultureInvariant)]
    private static partial Regex ArabicLetters();
    [GeneratedRegex(@"\b(categories|category|catalogue sections)\b|كات[يإ]?جور|تصنيف|فئه|فئات|اقسام", RegexOptions.IgnoreCase)]
    private static partial Regex CategoryQuestion();
    [GeneratedRegex(@"\b(subcategor(y|ies)|sub categories|sub category)\b|تصنيفات فرعي|اقسام فرعي|فئات فرعي|تصنيف فرعي|فرعيه", RegexOptions.IgnoreCase)]
    private static partial Regex SubcategoryQuestion();
    [GeneratedRegex(@"\b(how many|count|number of|total)\b|كم عدد|كم (في|عندكم|مهار|تصنيف|فئ|كات[يإ]?جور)|عدد", RegexOptions.IgnoreCase)]
    private static partial Regex CountQuestion();
    [GeneratedRegex(@"\b(pricing|price|subscription|membership|credits|plans|billing|plus|basic)\b|اشتراك|عضوي|اسعار|سعر|ارصده|رصيد|بلاس", RegexOptions.IgnoreCase)]
    private static partial Regex PlanQuestion();
    [GeneratedRegex(@"\bmy (plan|subscription|membership|balance|([a-z]+ )?credits)\b|\b(do i|am i) (have|on) plus\b|\bhow many (expert )?credits (do i have|are left)\b|رصيدي|اشتراكي|عضويتي|باقي (لي|الي)|كم (باقي|متبقي|ضايلي)|كم رصيد (معي|عندي)|كم (رصيد|جلسه) ضل|شو اشتراكي|حسابي بلاس", RegexOptions.IgnoreCase)]
    private static partial Regex PersonalPlanQuestion();
    [GeneratedRegex(@"\b(skills?|beginner|prerequisite|recommend|compare|start|learn)\b|مهار|مبتد|اتعلم|تعلمني|تنصح|ابدا", RegexOptions.IgnoreCase)]
    private static partial Regex SkillQuestion();
    [GeneratedRegex(@"\b(academic path|learning path|roadmap)\b|مسار|اكاديمي", RegexOptions.IgnoreCase)]
    private static partial Regex PathQuestion();
    [GeneratedRegex(@"\b(it|them|that|those|these|which one|more about|its|there)\b|هاي|هذي|هاذ|فيها|فيه|عنها|عنه|عليها|وحده|اتعلمها|اياهم|نفس|المزيد|التالي|وكيف|وهل|اياها", RegexOptions.IgnoreCase)]
    private static partial Regex FollowUpQuestion();
    [GeneratedRegex(@"^(?:please )?(show more|next page|more results|more|اظهر المزيد|ورجيني المزيد|المزيد|اعرض المزيد|الصفحه التاليه|كمل)$", RegexOptions.IgnoreCase)]
    private static partial Regex MoreQuestion();
    [GeneratedRegex(@"\b(beginner|beginners|novice)\b|مبتد|الصفر", RegexOptions.IgnoreCase)]
    private static partial Regex BeginnerQuestion();
}
