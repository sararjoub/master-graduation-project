namespace SkillsSwap.Services;

public sealed record AcademicPrerequisiteRule(string Skill, string[][]? Required = null,
    string[]? Recommended = null, string? English = null, string? Arabic = null);

public sealed record ResolvedAcademicRule(int SkillId, int[][] Required, int[] Recommended, string? Readiness);
public sealed record AcademicPrerequisitePlan(int SkillId, IReadOnlyList<int[]> OrderedAlternatives);

public static class AcademicPrerequisites
{
    private static readonly AcademicPrerequisiteRule[] Rules =
    [
        new("html-css"), new("javascript", Recommended: ["html-css"]),
        new("responsive-web-design", [["html-css"]]),
        new("react", [["html-css"], ["javascript"]], ["responsive-web-design"]),
        new("aspnet-core", [["csharp"]], ["html-css", "sql-databases"]),
        new("python"), new("csharp", English: "Familiarity with variables, loops and functions helps.",
            Arabic: "تفيد معرفة المتغيرات والحلقات والدوال."),
        new("sql-databases"), new("data-analysis", [["spreadsheet-fundamentals", "sql-databases"]], ["python"]),
        new("machine-learning", [["python"], ["practical-statistics"], ["data-analysis"]]),
        new("flutter", [["dart-fundamentals"]], English: "Review basic UI concepts before building the app.",
            Arabic: "راجع مفاهيم واجهة المستخدم الأساسية قبل بناء التطبيق."),
        new("git-github"), new("cybersecurity-basics"),
        new("cloud-devops", Recommended: ["git-github"], English: "Practise basic command-line use.",
            Arabic: "تدرّب على الاستخدام الأساسي لسطر الأوامر."),
        new("figma"), new("ui-ux-design", Recommended: ["figma"]), new("user-research", Recommended: ["ui-ux-design"]),
        new("graphic-design"), new("digital-illustration", Recommended: ["graphic-design", "color-and-composition"],
            English: "Basic drawing is useful. Composition practice alone does not cover drawing foundations.",
            Arabic: "تفيد أساسيات الرسم. تمارين التكوين وحدها لا تغطي هذه الأساسيات."),
        new("digital-marketing"), new("social-media-marketing", Recommended: ["digital-marketing"]),
        new("seo", Recommended: ["digital-marketing", "html-css"]),
        new("project-management", Recommended: ["entrepreneurship"]), new("entrepreneurship"),
        new("excel-finance", [["spreadsheet-fundamentals"]], English: "Review basic budgeting concepts.",
            Arabic: "راجع مفاهيم إعداد الميزانية الأساسية."),
        new("english-conversation"), new("arabic-for-non-native"),
        new("ielts-preparation", [["english-conversation"], ["english-reading-and-writing"]],
            English: "Check your listening practice and intermediate proficiency across all four English skills separately.",
            Arabic: "تحقّق بشكل مستقل من تدريب الاستماع ومن مستواك المتوسط في مهارات الإنجليزية الأربع."),
        new("mathematics"), new("study-skills"), new("yoga"),
        new("personal-training", [["movement-and-strength-fundamentals"]]),
        new("nutrition-basics"), new("meditation"), new("photography"),
        new("video-editing", Recommended: ["video-capture-fundamentals"], English: "Bring sample footage or capture your own clips.",
            Arabic: "حضّر لقطات للتدريب أو صوّر مقاطعك الخاصة."),
        new("guitar"), new("music-production", Recommended: ["home-audio-recording"],
            English: "Practise basic musical timing. Guitar is optional when relevant to your recording.",
            Arabic: "تدرّب على الإيقاع الأساسي. الغيتار اختياري إذا كان مناسبًا لتسجيلك."),
        new("crochet"), new("diy-crafts"), new("public-speaking"),
        new("presentation-skills", Recommended: ["public-speaking", "message-structuring-and-storytelling"]),
        new("academic-writing-and-argumentation", Recommended: ["english-reading-and-writing", "study-skills"],
            English: "Review academic reading and paragraph writing in the language you plan to write in.",
            Arabic: "راجع أساسيات القراءة الأكاديمية وكتابة الفقرات باللغة التي ستكتب بها."),
        new("color-and-composition"),
        new("crochet-project-design", [["crochet"]], English: "Check that you can read a basic crochet pattern.",
            Arabic: "تحقّق من قدرتك على قراءة نمط كروشيه أساسي."),
        new("dart-fundamentals"), new("english-reading-and-writing"), new("home-audio-recording"),
        new("message-structuring-and-storytelling"), new("mindful-habit-planning", Recommended: ["meditation"]),
        new("movement-and-strength-fundamentals"), new("practical-arabic-conversation", [["arabic-for-non-native"]]),
        new("practical-statistics"), new("spreadsheet-fundamentals"), new("video-capture-fundamentals", Recommended: ["photography"])
    ];

    static AcademicPrerequisites() => ValidateRegistry(Rules);

    public static void ValidateRegistry(IReadOnlyCollection<AcademicPrerequisiteRule> rules)
    {
        var bySlug = rules.ToDictionary(rule => rule.Skill, StringComparer.OrdinalIgnoreCase);
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visiting = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Visit(string slug)
        {
            if (visited.Contains(slug)) return;
            if (!visiting.Add(slug)) throw new InvalidOperationException($"Circular prerequisite: {slug}");
            var rule = bySlug[slug];
            foreach (var group in rule.Required ?? [])
            {
                if (group.Length == 0) throw new InvalidOperationException($"Empty prerequisite group: {slug}");
                foreach (var dependency in group)
                {
                    if (!bySlug.ContainsKey(dependency)) throw new InvalidOperationException($"Unknown prerequisite: {dependency}");
                    Visit(dependency);
                }
            }
            if ((rule.Recommended ?? []).Any(dependency => !bySlug.ContainsKey(dependency)))
                throw new InvalidOperationException($"Unknown recommendation: {slug}");
            visiting.Remove(slug);
            visited.Add(slug);
        }
        foreach (var slug in bySlug.Keys) Visit(slug);
    }

    public static IReadOnlyList<ResolvedAcademicRule> Resolve(IReadOnlyDictionary<string, int> published,
        IReadOnlySet<int> candidates, string lang) =>
        Rules.Where(rule => published.TryGetValue(rule.Skill, out var id) && candidates.Contains(id))
            .Select(rule => new ResolvedAcademicRule(published[rule.Skill],
                (rule.Required ?? []).Select(group => group.Where(published.ContainsKey).Select(slug => published[slug]).ToArray()).ToArray(),
                (rule.Recommended ?? []).Where(published.ContainsKey).Select(slug => published[slug]).Where(candidates.Contains).ToArray(),
                lang == "ar" ? rule.Arabic : rule.English))
            .ToArray();

    public static string? ValidateSequence(IEnumerable<int> orderedSkills, IEnumerable<int> explicitlyKnown,
        IReadOnlyList<ResolvedAcademicRule> rules)
    {
        var byId = rules.ToDictionary(rule => rule.SkillId);
        var ready = explicitlyKnown.ToHashSet();
        var issues = new List<string>();
        foreach (var skill in orderedSkills)
        {
            if (byId.TryGetValue(skill, out var rule))
                foreach (var alternatives in rule.Required)
                    if (!alternatives.Any(ready.Contains))
                        issues.Add(alternatives.Length == 0
                            ? $"Skill {skill} has an unavailable required prerequisite. Omit this skill."
                            : $"Skill {skill} requires an earlier or known skill from [{string.Join(", ", alternatives)}].");
            ready.Add(skill);
        }
        return issues.Count == 0 ? null : string.Join(" ", issues);
    }

    public static IReadOnlyList<AcademicPrerequisitePlan> Plan(IReadOnlySet<int> inScope, IReadOnlySet<int> known,
        IReadOnlyList<ResolvedAcademicRule> rules)
    {
        var byId = rules.ToDictionary(r => r.SkillId);

        IEnumerable<int[]> AddSkill(int id, int[] earlier)
        {
            if (known.Contains(id) || earlier.Contains(id))
                return [earlier];
            if (!inScope.Contains(id) || earlier.Length >= 6)
                return [];

            IEnumerable<int[]> sequences = [earlier];
            if (byId.TryGetValue(id, out var rule))
                foreach (var group in rule.Required)
                    sequences = sequences.SelectMany(prefix => group.SelectMany(option => AddSkill(option, prefix)));
            return sequences.Where(prefix => prefix.Length < 6).Select(prefix => prefix.Append(id).ToArray());
        }

        return rules.Where(rule => rule.Required.Length > 0 && inScope.Contains(rule.SkillId) && !known.Contains(rule.SkillId))
            .Select(rule => new AcademicPrerequisitePlan(rule.SkillId, AddSkill(rule.SkillId, [])
                .Select(sequence => sequence[..^1]).DistinctBy(sequence => string.Join(",", sequence))
                .OrderBy(sequence => sequence.Length).ToArray()))
            .ToArray();
    }
}
