using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using SkillsSwap.Data;
using SkillsSwap.Models;
using SkillsSwap.Services;

namespace SkillsSwap.Tests;

public sealed class SkillDiscoveryServiceTests
{
    [Fact]
    public async Task Exact_teaching_skill_member_appears_without_reciprocal_match()
    {
        await using var db = CreateDb(); var data = await SeedCatalogueAsync(db);
        var learner = await AddMemberAsync(db, "Learner");
        var teacher = await AddMemberAsync(db, "Teacher");
        db.UserSkills.Add(new() { UserId=teacher.Id, SkillId=data.Skill.Id, Intent=SkillIntent.Teach, Level=SkillLevel.Intermediate });
        await db.SaveChangesAsync();
        var result = await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug, learner.Id, new());
        Assert.Equal(teacher.Id, Assert.Single(result!.Partners).UserId);
    }

    [Theory]
    [InlineData(SkillIntent.Learn, AccountStatus.Active, true, true, false)]
    [InlineData(SkillIntent.Teach, AccountStatus.Suspended, true, true, false)]
    [InlineData(SkillIntent.Teach, AccountStatus.Closed, true, true, false)]
    [InlineData(SkillIntent.Teach, AccountStatus.Active, false, true, false)]
    [InlineData(SkillIntent.Teach, AccountStatus.Active, true, false, false)]
    [InlineData(SkillIntent.Teach, AccountStatus.Active, true, true, true)]
    public async Task Partner_eligibility_is_enforced(SkillIntent intent, AccountStatus status,
        bool confirmed, bool complete, bool expected)
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner");
        var candidate=await AddMemberAsync(db,"Candidate",status,confirmed,complete);
        db.UserSkills.Add(new(){UserId=candidate.Id,SkillId=data.Skill.Id,Intent=intent,Level=SkillLevel.Beginner});
        await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Equal(expected,result!.Partners.Any(x=>x.UserId==candidate.Id));
    }

    [Fact]
    public async Task Current_user_and_other_skill_teachers_are_excluded()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var other=await AddMemberAsync(db,"Other");
        db.UserSkills.AddRange(
            new(){UserId=learner.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Beginner},
            new(){UserId=other.Id,SkillId=data.OtherSkill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Beginner});
        await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Empty(result!.Partners);
    }

    [Theory]
    [InlineData(ExpertApplicationStatus.Approved,true)]
    [InlineData(ExpertApplicationStatus.UnderReview,false)]
    [InlineData(ExpertApplicationStatus.NeedsInformation,false)]
    [InlineData(ExpertApplicationStatus.Rejected,false)]
    [InlineData(ExpertApplicationStatus.Withdrawn,false)]
    [InlineData(ExpertApplicationStatus.Revoked,false)]
    public async Task Only_approved_skill_specific_experts_appear(ExpertApplicationStatus status,bool expected)
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var expert=await AddMemberAsync(db,"Expert");
        db.UserSkills.Add(new(){UserId=expert.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Advanced});
        await AddQualificationAsync(db, expert, data.Skill, status);
        await AddPaidPlusAsync(db, expert, DateTime.UtcNow);
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Equal(expected,result!.Experts.Any(x=>x.UserId==expert.Id));
    }

    [Theory]
    [InlineData("valid", true)]
    [InlineData("legacy", false)]
    [InlineData("basic", false)]
    [InlineData("expired", false)]
    [InlineData("unpaid", false)]
    [InlineData("future", false)]
    [InlineData("renewed", true)]
    [InlineData("suspended", false)]
    [InlineData("closed", false)]
    [InlineData("unconfirmed", false)]
    [InlineData("incomplete", false)]
    [InlineData("non-member", false)]
    [InlineData("removed", false)]
    [InlineData("restored", true)]
    [InlineData("draft", false)]
    [InlineData("category", false)]
    [InlineData("subcategory", false)]
    public async Task Current_service_eligibility_is_separate_from_approval(string scenario, bool expected)
    {
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        await using var db = CreateDb();
        var catalogue = await SeedCatalogueAsync(db);
        var expert = await AddMemberAsync(db, "Expert");
        var teacher = new UserSkill { UserId = expert.Id, SkillId = catalogue.Skill.Id, Intent = SkillIntent.Teach };
        if (scenario != "removed") db.UserSkills.Add(teacher);
        if (scenario == "restored")
        {
            await db.SaveChangesAsync();
            db.UserSkills.Remove(teacher);
            await db.SaveChangesAsync();
            db.UserSkills.Add(teacher);
        }
        if (scenario == "legacy")
        {
            db.ExpertApplications.Add(new ExpertApplication { UserId = expert.Id, SkillId = catalogue.Skill.Id,
                Status = ExpertApplicationStatus.Approved });
            await db.SaveChangesAsync();
        }
        else await AddQualificationAsync(db, expert, catalogue.Skill, ExpertApplicationStatus.Approved);
        if (scenario != "basic")
        {
            var payment = await AddPaidPlusAsync(db, expert, now);
            if (scenario == "expired" || scenario == "renewed") payment.Subscription.EndsAtUtc = now;
            if (scenario == "future") payment.Subscription.StartsAtUtc = now.AddMinutes(1);
            if (scenario == "unpaid") payment.Status = PaymentStatus.Pending;
            if (scenario == "renewed") await AddPaidPlusAsync(db, expert, now);
        }
        if (scenario == "suspended") expert.Status = AccountStatus.Suspended;
        if (scenario == "closed") expert.Status = AccountStatus.Closed;
        if (scenario == "unconfirmed") expert.EmailConfirmed = false;
        if (scenario == "incomplete") expert.IsProfileComplete = false;
        if (scenario == "non-member") db.UserRoles.Remove(await db.UserRoles.SingleAsync(r => r.UserId == expert.Id));
        if (scenario == "draft") catalogue.Skill.Status = PublicationStatus.Draft;
        if (scenario == "category") catalogue.Category.IsActive = false;
        if (scenario == "subcategory") catalogue.SubCategory.IsActive = false;
        await db.SaveChangesAsync();
        var service = new ExpertEligibilityService(db, new FixedTime(now));
        Assert.Equal(expected, await service.CanProvideAsync(expert.Id, catalogue.Skill.Id));
        Assert.False(await service.CanProvideAsync(expert.Id, catalogue.OtherSkill.Id));
        Assert.Equal(ExpertApplicationStatus.Approved, (await db.ExpertApplications.SingleAsync()).Status);
    }

    private static async Task AddQualificationAsync(ApplicationDbContext db, ApplicationUser expert, Skill skill, ExpertApplicationStatus status)
    {
        var application = new ExpertApplication { UserId = expert.Id, SkillId = skill.Id, Status = status };
        db.Add(application);
        await db.SaveChangesAsync();
        var revision = new ExpertApplicationRevision { ExpertApplicationId = application.Id, RevisionNumber = 1,
            SubmittedByUserId = expert.Id, Experience = "Private experience", TeachingApproach = "Private teaching" };
        db.Add(revision);
        await db.SaveChangesAsync();
        application.CurrentRevisionNumber = 1;
        db.Add(new ExpertApplicationEvent { ExpertApplicationId = application.Id, RevisionId = revision.Id, ActorUserId = expert.Id,
            Type = ExpertApplicationEventType.Approved, NewStatus = ExpertApplicationStatus.Approved });
        db.AddRange(Enum.GetValues<ExpertDocumentType>().Select(type => new ExpertApplicationDocument
        {
            Id = Guid.NewGuid(), RevisionId = revision.Id, Type = type, DisplayFileName = "Synthetic.pdf",
            StorageKey = Guid.NewGuid().ToString("N"), SizeBytes = 100, Status = ExpertDocumentStatus.Clean
        }));
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Paid_learner_entitlement_is_checked_by_both_discovery_and_direct_expert_profile()
    {
        await using var db = CreateDb();
        var catalogue = await SeedCatalogueAsync(db);
        var expert = await AddMemberAsync(db, "Expert");
        var learner = await AddMemberAsync(db, "Learner");
        var now = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        catalogue.Skill.AccessTier = AccessTier.Plus;
        db.UserSkills.Add(new UserSkill { UserId = expert.Id, SkillId = catalogue.Skill.Id, Intent = SkillIntent.Teach });
        await AddQualificationAsync(db, expert, catalogue.Skill, ExpertApplicationStatus.Approved);
        await AddPaidPlusAsync(db, expert, now);
        var service = new SkillDiscoveryService(db, new FixedTime(now));
        Assert.Null(await service.DiscoverAsync(catalogue.Skill.Slug, learner.Id, new()));
        Assert.Null(await service.ExpertProfileAsync(learner.Id, expert.Id, catalogue.Skill.Id, default));
        await AddPaidPlusAsync(db, learner, now);
        Assert.Single((await service.DiscoverAsync(catalogue.Skill.Slug, learner.Id, new()))!.Experts);
        Assert.NotNull(await service.ExpertProfileAsync(learner.Id, expert.Id, catalogue.Skill.Id, default));
    }

    private static async Task<Payment> AddPaidPlusAsync(ApplicationDbContext db, ApplicationUser expert, DateTime now)
    {
        var plan = await db.Plans.SingleOrDefaultAsync(p => p.Code == SubscriptionTerms.Plus);
        var payment = new Payment { Amount = 10, Status = PaymentStatus.Paid, Subscription = new Subscription
        {
            UserId = expert.Id, Plan = plan ?? new Plan { Code = SubscriptionTerms.Plus },
            Status = SubscriptionStatus.Active, StartsAtUtc = now, EndsAtUtc = now.AddDays(1)
        } };
        db.Add(payment);
        await db.SaveChangesAsync();
        return payment;
    }

    private sealed class FixedTime(DateTime utc) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => new(utc); }

    [Fact]
    public async Task Approval_for_another_skill_does_not_verify_candidate()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var expert=await AddMemberAsync(db,"Expert");
        db.UserSkills.Add(new(){UserId=expert.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Advanced});
        db.ExpertApplications.Add(new(){UserId=expert.Id,SkillId=data.OtherSkill.Id,Status=ExpertApplicationStatus.Approved,Experience="X",TeachingApproach="Y"});
        await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Empty(result!.Experts); Assert.Single(result.Partners);
    }

    [Theory]
    [InlineData(PublicationStatus.Archived,true,true)]
    [InlineData(PublicationStatus.Draft,true,true)]
    [InlineData(PublicationStatus.Published,false,true)]
    [InlineData(PublicationStatus.Published,true,false)]
    public async Task Unavailable_catalogue_hierarchy_is_not_exposed(PublicationStatus status,bool subActive,bool categoryActive)
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        data.Skill.Status=status; data.SubCategory.IsActive=subActive; data.Category.IsActive=categoryActive; await db.SaveChangesAsync();
        Assert.Null(await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,Guid.NewGuid(),new()));
    }

    [Fact]
    public async Task Invalid_skill_is_safe_and_empty_results_are_truthful()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var service=new SkillDiscoveryService(db);
        Assert.Null(await service.DiscoverAsync("does-not-exist",Guid.NewGuid(),new()));
        var result=await service.DiscoverAsync(data.Skill.Slug,Guid.NewGuid(),new());
        Assert.NotNull(result); Assert.Empty(result.Partners); Assert.Empty(result.Experts);
    }

    [Fact]
    public void Public_discovery_model_does_not_expose_private_account_fields()
    {
        var names=typeof(DiscoveryPersonViewModel).GetProperties().Select(x=>x.Name).ToHashSet();
        Assert.DoesNotContain("Email",names); Assert.DoesNotContain("PasswordHash",names);
        Assert.DoesNotContain("SecurityStamp",names); Assert.DoesNotContain("PhoneNumber",names);
    }

    [Fact]
    public async Task Search_level_and_new_partner_without_reviews_work()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var candidate=await AddMemberAsync(db,"Nora Teacher");
        db.UserSkills.Add(new(){UserId=candidate.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Advanced}); await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new(){Search="Nora",Level=SkillLevel.Advanced});
        var person=Assert.Single(result!.Partners); Assert.Null(person.Rating); Assert.Equal(0,person.ReviewCount);
    }

    [Fact]
    public async Task Administrative_accounts_are_not_learning_partners()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var admin=await AddMemberAsync(db,"Admin member");
        var role=new IdentityRole<Guid>{Id=Guid.NewGuid(),Name="Admin",NormalizedName="ADMIN"}; db.Roles.Add(role);
        db.UserRoles.Add(new(){UserId=admin.Id,RoleId=role.Id});
        db.UserSkills.Add(new(){UserId=admin.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Advanced});
        await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Empty(result!.Partners);
    }

    [Fact]
    public async Task Unsafe_profile_image_url_is_not_exposed()
    {
        await using var db=CreateDb(); var data=await SeedCatalogueAsync(db);
        var learner=await AddMemberAsync(db,"Learner"); var teacher=await AddMemberAsync(db,"Teacher");
        teacher.ProfileImageUrl="javascript:alert(1)";
        db.UserSkills.Add(new(){UserId=teacher.Id,SkillId=data.Skill.Id,Intent=SkillIntent.Teach,Level=SkillLevel.Beginner});
        await db.SaveChangesAsync();
        var result=await new SkillDiscoveryService(db).DiscoverAsync(data.Skill.Slug,learner.Id,new());
        Assert.Null(Assert.Single(result!.Partners).ProfileImageUrl);
    }

    private static ApplicationDbContext CreateDb() => new(new DbContextOptionsBuilder<ApplicationDbContext>()
        .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static async Task<(Category Category,SubCategory SubCategory,Skill Skill,Skill OtherSkill)> SeedCatalogueAsync(ApplicationDbContext db)
    {
        var category=new Category{NameEn="Technology",NameAr="Technology",Slug="technology",IsActive=true};
        var sub=new SubCategory{Category=category,NameEn="Development",NameAr="Development",Slug="development",IsActive=true};
        var skill=new Skill{SubCategory=sub,NameEn="C Sharp",NameAr="C Sharp",Slug="c-sharp",Description="Test",Status=PublicationStatus.Published};
        var other=new Skill{SubCategory=sub,NameEn="Python",NameAr="Python",Slug="python",Description="Test",Status=PublicationStatus.Published};
        db.AddRange(category,sub,skill,other);
        var memberRole=new IdentityRole<Guid>{Id=Guid.NewGuid(),Name="Member",NormalizedName="MEMBER"}; db.Roles.Add(memberRole);
        await db.SaveChangesAsync(); return(category,sub,skill,other);
    }

    private static async Task<ApplicationUser> AddMemberAsync(ApplicationDbContext db,string name,
        AccountStatus status=AccountStatus.Active,bool confirmed=true,bool complete=true)
    {
        var user=new ApplicationUser{Id=Guid.NewGuid(),FullName=name,UserName=$"{Guid.NewGuid()}@test.local",NormalizedUserName=Guid.NewGuid().ToString(),EmailConfirmed=confirmed,IsProfileComplete=complete,Status=status};
        db.Users.Add(user); await db.SaveChangesAsync();
        var roleId=await db.Roles.Where(x=>x.NormalizedName=="MEMBER").Select(x=>x.Id).SingleAsync();
        db.UserRoles.Add(new IdentityUserRole<Guid>{UserId=user.Id,RoleId=roleId}); await db.SaveChangesAsync(); return user;
    }
}
