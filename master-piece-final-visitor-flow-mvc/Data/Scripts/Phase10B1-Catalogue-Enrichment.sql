-- Phase 10B.1. Apply explicitly after backup. No schema changes.
-- sqlcmd -S localhost -E -C -b -f 65001 -d <target> -v ExpectedDatabase="<target>" -i Phase10B1-Catalogue-Enrichment.sql
SET NOCOUNT ON;
SET XACT_ABORT ON;
IF DB_NAME() <> N'$(ExpectedDatabase)' OR DB_NAME() IN (N'master',N'model',N'msdb',N'tempdb')
    THROW 51000, 'Wrong target database.', 1;

DECLARE @Descriptions table (Slug nvarchar(120) PRIMARY KEY, Description nvarchar(1500) NOT NULL);
INSERT @Descriptions VALUES
    (N'html-css', N'Build a semantic HTML page and style it with CSS selectors, the box model, and a simple layout. Requires basic file and browser use.'),
    (N'javascript', N'Use variables, functions, DOM events, and basic debugging to add interaction to an HTML page. Requires basic HTML and CSS.'),
    (N'responsive-web-design', N'Adapt an existing page for phones and desktops with flexible layouts, media queries, and responsive images. Requires HTML and CSS.'),
    (N'react', N'Build a component-based interface with props, state, and forms. Requires JavaScript functions, arrays, modules, and HTML/CSS.'),
    (N'aspnet-core', N'Build a small MVC feature with routing, Razor forms, server validation, and data access. Requires foundational C# and web concepts.'),
    (N'python', N'Write and debug small programs using variables, loops, functions, and lists. No prior programming required.'),
    (N'csharp', N'Use collections, classes, exception handling, and basic LINQ in a small application. Requires familiarity with variables, loops, and functions.'),
    (N'sql-databases', N'Model related tables and retrieve data with filters, joins, and grouping. Requires basic tabular data literacy.'),
    (N'data-analysis', N'Clean a small dataset, summarize patterns, and explain a chart with its limitations. Requires basic spreadsheets, SQL, or Python.'),
    (N'machine-learning', N'Train and evaluate a small supervised model with held-out data and suitable metrics. Requires Python, data preparation, and practical statistics.'),
    (N'flutter', N'Build and debug a multi-screen Flutter app with forms, navigation, and state. Requires Dart fundamentals and basic UI concepts.'),
    (N'git-github', N'Track a project with commits and branches, then review a change through a pull request. Requires basic file management.'),
    (N'cybersecurity-basics', N'Recognize phishing, apply secure account practices, and explain least privilege and safe update habits. Requires basic computer use.'),
    (N'cloud-devops', N'Explain environments and build a small repeatable deployment workflow with version control, logs, and a rollback plan. Requires Git and basic command-line skills.'),
    (N'figma', N'Create wireframes and a clickable prototype using frames, reusable components, and layout tools. No prior design software required.'),
    (N'ui-ux-design', N'Turn a user goal into an accessible flow and refine a prototype after a usability review. Requires basic wireframing.'),
    (N'user-research', N'Plan interviews or usability sessions, synthesize observations, and explain limitations. Requires basic user-centred design and a research question.'),
    (N'graphic-design', N'Use typography, hierarchy, color, and alignment to communicate one message in a visual composition. No prior design software required.'),
    (N'digital-illustration', N'Develop a digital illustration from thumbnail to finished piece using layers, values, and color. Requires basic drawing and composition.'),
    (N'digital-marketing', N'Define an audience, objective, channel, and simple campaign metric. No prior marketing required.'),
    (N'social-media-marketing', N'Create a short content calendar and interpret engagement against a campaign goal. Requires basic digital marketing.'),
    (N'seo', N'Assess search intent, improve page structure, and evaluate organic performance indicators. Requires digital marketing basics and familiarity with web content.'),
    (N'project-management', N'Define scope, milestones, responsibilities, and risks for a small project. Requires a project idea and basic planning skills.'),
    (N'entrepreneurship', N'Frame a customer problem, test a value proposition, and outline a low-cost experiment. No prior business experience required.'),
    (N'excel-finance', N'Build a budget and compare scenarios using spreadsheet formulas and checks. Requires spreadsheet fundamentals and basic budget concepts.'),
    (N'english-conversation', N'Introduce yourself, ask follow-up questions, and sustain short everyday exchanges in English. Supports learners with little spoken English.'),
    (N'arabic-for-non-native', N'Recognize common Arabic greetings and phrases and practise basic pronunciation in short exchanges. No prior Arabic required.'),
    (N'ielts-preparation', N'Practise timed IELTS tasks, use scoring criteria to review responses, and plan targeted revision. Requires intermediate English reading, writing, listening, and speaking.'),
    (N'mathematics', N'Use fractions, percentages, and elementary equations to explain solutions to practical problems. Requires basic arithmetic.'),
    (N'study-skills', N'Design a short study plan and use retrieval practice and self-checks to adjust it. No specialist prerequisites.'),
    (N'yoga', N'Learn introductory poses and breathing cues and adapt a short routine to personal comfort. No prior yoga required; educational practice only.'),
    (N'personal-training', N'Explain exercise selection, progression, and clear coaching cues for a sample beginner routine. Requires movement and strength foundations; educational practice only.'),
    (N'nutrition-basics', N'Read food labels and compare common food groups and serving sizes. No prior nutrition study required; general education only.'),
    (N'meditation', N'Practise a short attention exercise, notice distraction, and reflect on consistency. No prior meditation required; general education only.'),
    (N'photography', N'Use framing, exposure, and light to produce and critique a coherent set of photographs. Requires access to a camera or phone.'),
    (N'video-editing', N'Organize footage, cut a short sequence, balance audio, and export a video. Requires basic video capture or sample footage.'),
    (N'guitar', N'Tune a guitar, practise basic chord changes, and play a simple rhythm at a steady tempo. Requires access to a guitar.'),
    (N'music-production', N'Arrange and edit a short track and balance levels in a digital audio workstation. Requires basic audio recording and musical timing.'),
    (N'crochet', N'Work foundation chains and basic stitches to complete a small swatch. Requires a hook and yarn.'),
    (N'diy-crafts', N'Plan materials and assemble a simple handmade object while using tools safely. No prior craft experience required.'),
    (N'public-speaking', N'Deliver a short talk with clear pacing, voice, and audience focus, then use feedback to improve it. Requires a topic to practise.'),
    (N'presentation-skills', N'Organize key points, build clear visuals, and rehearse a short presentation with feedback. Requires basic public speaking and message structure.'),
    (N'paython', N'Practise beginner Python syntax, variables, and small scripts. Requires basic computer use.');

DECLARE @Additions table (CategorySlug nvarchar(120), SubCategorySlug nvarchar(120), Slug nvarchar(120) PRIMARY KEY,
    NameEn nvarchar(120), NameAr nvarchar(120), Level int, AccessTier int, Description nvarchar(1500));
INSERT @Additions VALUES
    (N'technology', N'programming-data', N'practical-statistics', N'Practical Statistics', N'الإحصاء التطبيقي', 1, 0, N'Summarize a dataset, interpret variation, and discuss sampling limitations. Requires basic arithmetic and familiarity with tables.'),
    (N'technology', N'mobile-cloud-security', N'dart-fundamentals', N'Dart Fundamentals', N'أساسيات Dart', 0, 0, N'Write small Dart programs with functions, collections, classes, and introductory async operations. Basic programming familiarity is helpful.'),
    (N'design-creative', N'visual-arts', N'color-and-composition', N'Color and Composition', N'اللون والتكوين', 1, 0, N'Compare alternative compositions and apply color contrast and visual hierarchy in two sketches. Requires basic drawing or graphic design.'),
    (N'business', N'management-finance', N'spreadsheet-fundamentals', N'Spreadsheet Fundamentals', N'أساسيات الجداول الإلكترونية', 0, 0, N'Create a structured spreadsheet, use basic formulas, and check values against the source. Requires basic computer use.'),
    (N'languages-education', N'languages', N'english-reading-and-writing', N'English Reading and Writing', N'القراءة والكتابة بالإنجليزية', 1, 0, N'Summarize a short text and write a coherent paragraph for peer feedback. Requires basic English vocabulary and grammar.'),
    (N'languages-education', N'languages', N'practical-arabic-conversation', N'Practical Arabic Conversation', N'المحادثة العربية العملية', 1, 0, N'Practise everyday dialogues, ask for clarification, and revise phrasing with a partner. Requires basic Arabic greetings and phrases.'),
    (N'languages-education', N'academic-skills', N'academic-writing-and-argumentation', N'Academic Writing and Argumentation', N'الكتابة الأكاديمية وبناء الحجة', 2, 1, N'Turn a research question into a structured argument and evaluate evidence and sources. Requires basic academic reading and writing.'),
    (N'health-wellness', N'fitness', N'movement-and-strength-fundamentals', N'Movement and Strength Fundamentals', N'أساسيات الحركة والقوة', 0, 0, N'Identify common movement patterns and describe general technique and progression. No formal prerequisites; educational practice only.'),
    (N'health-wellness', N'wellness', N'mindful-habit-planning', N'Mindful Habit Planning', N'تخطيط العادات بوعي', 1, 0, N'Design a manageable routine, track adherence, and discuss practical barriers. Requires familiarity with a simple reflection or attention exercise.'),
    (N'media-lifestyle', N'photo-video', N'video-capture-fundamentals', N'Video Capture Fundamentals', N'أساسيات تصوير الفيديو', 1, 0, N'Capture a short sequence with deliberate framing, lighting, and clear sound. Requires basic camera or phone use.'),
    (N'media-lifestyle', N'music', N'home-audio-recording', N'Home Audio Recording', N'التسجيل الصوتي المنزلي', 1, 0, N'Record an instrument or voice at home and review input levels and background noise. Requires access to basic recording equipment.'),
    (N'media-lifestyle', N'handmade', N'crochet-project-design', N'Crochet Project Design', N'تصميم مشاريع الكروشيه', 2, 1, N'Adapt a crochet pattern, calculate measurements from a swatch, and review the finished project. Requires basic stitches and pattern reading.'),
    (N'media-lifestyle', N'communication', N'message-structuring-and-storytelling', N'Message Structuring and Storytelling', N'هيكلة الرسالة والسرد', 0, 0, N'Organize a message around one idea and support it with a short story suited to the audience. No prior speaking training required.');

BEGIN TRANSACTION;
DECLARE @lock int;
EXEC @lock = sys.sp_getapplock @Resource=N'SkillSwap:Catalogue:Phase10B1', @LockMode='Exclusive',
    @LockOwner='Transaction', @LockTimeout=10000;
IF @lock < 0 THROW 51001, 'Cannot lock the catalogue enrichment.', 1;

IF EXISTS (
    SELECT 1 FROM @Additions a
    WHERE (SELECT COUNT(*) FROM dbo.SubCategories sc JOIN dbo.Categories c ON c.Id=sc.CategoryId
           WHERE sc.Slug=a.SubCategorySlug AND c.Slug=a.CategorySlug AND sc.IsActive=1 AND c.IsActive=1) <> 1)
    THROW 51002, 'An expected active category/subcategory is missing or ambiguous.', 1;

IF EXISTS (
    SELECT 1 FROM @Additions a JOIN dbo.SubCategories sc ON sc.Slug=a.SubCategorySlug
    JOIN dbo.Categories c ON c.Id=sc.CategoryId AND c.Slug=a.CategorySlug
    JOIN dbo.Skills s WITH (UPDLOCK,HOLDLOCK) ON s.Slug=a.Slug OR
        (s.SubCategoryId=sc.Id AND LTRIM(RTRIM(s.NameEn))=a.NameEn)
    WHERE s.Slug<>a.Slug OR s.SubCategoryId<>sc.Id OR s.NameEn<>a.NameEn OR s.NameAr<>a.NameAr OR
          s.Level<>a.Level OR s.AccessTier<>a.AccessTier OR s.Status<>1)
    THROW 51003, 'An existing skill conflicts with an approved addition.', 1;

UPDATE s SET Description=d.Description
FROM dbo.Skills s JOIN @Descriptions d ON d.Slug=s.Slug
WHERE s.Description = N'Learn '+s.NameEn+N' through community guidance and structured practice.'
   OR (s.Slug=N'paython' AND s.Description=N'programming language');
DECLARE @DescriptionsUpdated int = @@ROWCOUNT;

INSERT dbo.Skills(SubCategoryId, Slug, NameEn, NameAr, Level, AccessTier, Description, Status)
SELECT sc.Id,a.Slug,a.NameEn,a.NameAr,a.Level,a.AccessTier,a.Description,1
FROM @Additions a JOIN dbo.SubCategories sc ON sc.Slug=a.SubCategorySlug AND sc.IsActive=1
JOIN dbo.Categories c ON c.Id=sc.CategoryId AND c.Slug=a.CategorySlug AND c.IsActive=1
WHERE NOT EXISTS (SELECT 1 FROM dbo.Skills s WITH (UPDLOCK,HOLDLOCK) WHERE s.Slug=a.Slug);
DECLARE @SkillsInserted int = @@ROWCOUNT;
COMMIT;

SELECT @DescriptionsUpdated AS DescriptionsUpdated, @SkillsInserted AS SkillsInserted;
SELECT s.Id,s.Slug,s.NameEn,sc.NameEn AS SubCategory,s.Level,s.AccessTier,s.Status
FROM @Additions a JOIN dbo.Skills s ON s.Slug=a.Slug
JOIN dbo.SubCategories sc ON sc.Id=s.SubCategoryId ORDER BY sc.Id,s.NameEn;

