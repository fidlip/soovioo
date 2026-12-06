using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Soovioo.Api.Auth;
using Soovioo.Api.Common;
using Soovioo.Api.Evidence;
using Soovioo.Api.People;
using Soovioo.Api.SchoolYears;
using Soovioo.Api.Timetable;

namespace Soovioo.Api.Data;

/// <summary>The development test school "Testovací škola" (slug skola) with
/// the demo accounts admin/ucitel/rodic/zak and their "&lt;username&gt;123"
/// passwords, which the e2e tests sign in with. Only with
/// <c>Seed:DemoAccounts</c>, once, on a database without school accounts: a
/// real deployment starts without schools, the backoffice founds them.</summary>
public static class TestSchoolSeed
{
    // Not "demo": that slug (and "demo-*") belongs to the "Vyzkoušet" demo
    // schools, see Demo/DemoSlugs.
    public const string Slug = "skola";

    public static void Run(AppDbContext db, bool demoAccounts)
    {
        if (!demoAccounts
            || db.Users.IgnoreQueryFilters().Any(u => u.SchoolId != null)
            || db.Schools.IgnoreQueryFilters().Any(s => s.Slug == Slug))
        {
            return;
        }

        var today = SchoolClock.Today(TimeProvider.System);
        var startYear = today.Month >= 9 ? today.Year : today.Year - 1;
        var foundedAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

        var school = new School
        {
            Name = "Testovací škola",
            Slug = Slug,
            CreatedAt = foundedAt,
            SetupCompletedAt = foundedAt,
            // RED_IZO/IZO straight from MŠMT's own matrika test-portal
            // screenshots (the "Osmá testová škola" walkthrough examples),
            // so this is recognizably a documented test fixture rather
            // than a made-up, real-looking identifier.
            RedIzo = "700000089",
            Izo = "308000048",
            Street = "Školní 8",
            City = "Praha 1",
            PostalCode = "110 00",
            DirectorName = "Mgr. Jana Ředitelová",
            Email = "skola@demo.cz",
            Phone = "+420 123 456 789",
        };
        RoleSeeder.AddMissing(school);
        db.Schools.Add(school);
        db.SaveChanges();
        var schoolId = school.Id;

        var schoolClass = new SchoolClass { Name = "5.A", SchoolId = schoolId, Rocnik = 5, TeachingLanguage = "čeština" };
        var math = new Subject { Name = "Matematika", SchoolId = schoolId, Abbreviation = "M" };
        var czech = new Subject { Name = "Český jazyk", SchoolId = schoolId, Abbreviation = "Čj" };
        var english = new Subject { Name = "Anglický jazyk", SchoolId = schoolId, Abbreviation = "Aj" };
        var homeroom = new Classroom { Name = "12", SchoolId = schoolId, Type = ClassroomType.Homeroom };
        db.SchoolClasses.Add(schoolClass);
        db.Subjects.AddRange(math, czech, english);
        db.Classrooms.AddRange(homeroom,
            new Classroom { Name = "Tělocvična", ShortName = "Tv", SchoolId = schoolId, Type = ClassroomType.Gym, Capacity = 30 });

        // Typical ZŠ bell schedule.
        (int Number, TimeOnly Start, TimeOnly End)[] periods =
        [
            (1, new(8, 0), new(8, 45)),
            (2, new(8, 55), new(9, 40)),
            (3, new(10, 0), new(10, 45)),
            (4, new(10, 55), new(11, 40)),
            (5, new(11, 50), new(12, 35)),
            (6, new(12, 45), new(13, 30)),
        ];
        db.SchoolPeriods.AddRange(periods.Select(p => new SchoolPeriod
        {
            SchoolId = schoolId, PeriodNumber = p.Number, StartTime = p.Start, EndTime = p.End,
        }));
        db.SaveChanges();

        var pupil = new StudentProfile
        {
            Person = new Person { SchoolId = schoolId, FirstName = "Jan", LastName = "Novák" },
            SchoolClassId = schoolClass.Id,
            SchoolId = schoolId,
            DateOfBirth = new DateOnly(2015, 3, 10),
            Gender = Gender.Male,
            CitizenshipQualifier = "3",
            CountryCode = "203", // RAST: Česká republika
            Street = "Žákovská 12",
            MunicipalityCode = "500054", // RAUJ: Praha 1
            PostalCode = "110 00",
            CatchmentArea = true,
            EnrollmentDate = new DateOnly(2020, 9, 1),
            ContactPhone = "+420 777 123 456",
            ContactEmail = "rodic.novak@example.cz",
        };
        db.Students.Add(pupil);

        var roles = school.Roles.ToDictionary(r => r.BuiltIn!.Value);
        var hasher = new PasswordHasher<User>();
        User Account(string username, UserRole role)
        {
            var user = new User { Username = username, PasswordHash = "", ActiveRole = roles[role], SchoolId = schoolId };
            user.PasswordHash = hasher.HashPassword(user, $"{username}123");
            db.Users.Add(user);
            return user;
        }
        var admin = Account("admin", UserRole.Admin);
        var teacher = Account("ucitel", UserRole.Teacher);
        var parent = Account("rodic", UserRole.Parent);
        var pupilAccount = Account("zak", UserRole.Student);
        db.SaveChanges();

        Person PersonOf(User user, string firstName, string lastName)
        {
            var person = new Person { UserId = user.Id, FirstName = firstName, LastName = lastName, SchoolId = schoolId };
            db.Persons.Add(person);
            return person;
        }
        PersonOf(admin, "Alena", "Správcová");
        db.TeacherProfiles.Add(new TeacherProfile
        {
            Person = PersonOf(teacher, "Jana", "Učitelová"),
            SchoolId = schoolId,
            ContractedHours = 22,
            Qualifications =
            [
                new TeacherQualification { SchoolId = schoolId, SubjectId = math.Id },
                new TeacherQualification { SchoolId = schoolId, SubjectId = czech.Id },
            ],
        });
        db.ParentProfiles.Add(new ParentProfile
        {
            Person = PersonOf(parent, "Petr", "Novák"),
            SchoolId = schoolId,
            Children = [new ParentStudent { StudentId = pupil.Id, SchoolId = schoolId }],
        });
        pupil.Person.UserId = pupilAccount.Id;
        schoolClass.ClassTeacherId = teacher.Id;

        // The school works right away: the school year running today with
        // its published timetable.
        db.SchoolYears.Add(SchoolYear.Create(schoolId, startYear, MsmtCalendar.For(startYear)).WithDaysOff(null));
        var version = new TimetableVersion
        {
            SchoolId = schoolId,
            Name = $"Rozvrh {startYear}/{(startYear + 1) % 100:00}",
            ValidFrom = new DateOnly(startYear, 9, 1),
            Status = TimetableVersionStatus.Published,
            CreatedAt = foundedAt,
            PublishedAt = foundedAt,
        };
        db.TimetableVersions.Add(version);
        TimetableEntry Lesson(Subject subject, DayOfWeek day, int period, WeekParity parity = WeekParity.Every) => new()
        {
            SchoolId = schoolId, TimetableVersion = version, SchoolClassId = schoolClass.Id, SubjectId = subject.Id,
            DayOfWeek = day, PeriodNumber = period, WeekParity = parity, TeacherId = teacher.Id,
        };
        var firstLesson = Lesson(math, DayOfWeek.Monday, 1);
        firstLesson.ClassroomId = homeroom.Id;
        db.TimetableEntries.AddRange(
            firstLesson,
            Lesson(czech, DayOfWeek.Monday, 2),
            Lesson(english, DayOfWeek.Tuesday, 1, WeekParity.Odd),
            Lesson(math, DayOfWeek.Wednesday, 3));

        // A group whose lessons no longer change: Jan Novák in English with
        // "ucitel" (the e2e tests' group with homework).
        var group = new StudentGroup
        {
            SchoolId = schoolId, TimetableVersion = version, Name = "Seminář Aj", SubjectId = english.Id, TeacherId = teacher.Id,
            HoursPerWeek = 1,
            Classes = [new StudentGroupClass { SchoolId = schoolId, SchoolClassId = schoolClass.Id }],
            Members = [new StudentGroupMember { SchoolId = schoolId, StudentId = pupil.Id }],
        };
        db.StudentGroups.Add(group);
        db.TimetableEntries.Add(new TimetableEntry
        {
            SchoolId = schoolId, TimetableVersion = version, SchoolClassId = schoolClass.Id, StudentGroup = group,
            SubjectId = english.Id, DayOfWeek = DayOfWeek.Friday, PeriodNumber = 6, TeacherId = teacher.Id,
        });
        db.SaveChanges();
    }
}
