using System.Text;
using System.Text.Json.Serialization;
using Hangfire;
using Hangfire.PostgreSql;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using QuestPDF.Infrastructure;
using Soovioo.Api.Auth;
using Soovioo.Api.Common;
using Soovioo.Api.Data;
using Soovioo.Api.Email;
using Soovioo.Api.Evidence;
using Soovioo.Api.Matrika;
using Soovioo.Api.Messaging;
using Soovioo.Api.Notifications;
using Soovioo.Api.Payments;
using Soovioo.Api.People;
using Soovioo.Api.Reference;

QuestPDF.Settings.License = LicenseType.Community;

// Windows-1250 is required (not .NET's default) for the matrika XML export —
// it's not included by default outside .NET Framework.
System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

var builder = WebApplication.CreateBuilder(args);

// Add services to the container.

builder.Services.AddControllers(options =>
    {
        // Validation error keys follow the JSON names (camelCase) the client
        // sends, so the web app can map them back onto its form fields.
        options.ModelMetadataDetailsProviders.Add(new Microsoft.AspNetCore.Mvc.ModelBinding.Metadata.SystemTextJsonValidationMetadataProvider());
        options.Filters.Add<Soovioo.Api.Support.SupportModeScopeFilter>();
    })
    .AddJsonOptions(options =>
        options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
// Learn more about configuring OpenAPI at https://aka.ms/aspnet/openapi
builder.Services.AddOpenApi();

var connectionString = builder.Configuration.GetConnectionString("Default");

builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentSchoolContext, HttpCurrentSchoolContext>();
builder.Services.AddScoped<MatrikaExportService>();
builder.Services.AddScoped<JwtTokenFactory>();
builder.Services.AddSingleton<RolePermissionCache>();
builder.Services.AddScoped<RefreshTokenService>();
builder.Services.AddScoped<AuthSessionService>();
builder.Services.AddScoped<Soovioo.Api.Support.SupportSessionService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<AuthCookieOptions>(builder.Configuration.GetSection("AuthCookie"));
builder.Services.AddScoped<MessageAttachmentStorageService>();
builder.Services.AddScoped<Soovioo.Api.Support.SupportReset>();
builder.Services.AddScoped<Soovioo.Api.People.PhotoStorage>();
builder.Services.AddScoped<Soovioo.Api.People.PhotoAccess>();
builder.Services.AddScoped<Soovioo.Api.People.NameLabels>();
builder.Services.AddScoped<Soovioo.Api.People.Nicknames>();
builder.Services.AddKeyedScoped<IEmailSender, SmtpEmailSender>(SmtpEmailSender.Key);
builder.Services.AddScoped<IEmailSender, Soovioo.Api.Demo.DemoAwareEmailSender>();
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection("Smtp"));
builder.Services.Configure<AppLinkOptions>(builder.Configuration.GetSection("App"));
builder.Services.Configure<Soovioo.Api.Demo.DemoOptions>(builder.Configuration.GetSection("Demo"));
builder.Services.Configure<Soovioo.Api.Support.SupportOptions>(builder.Configuration.GetSection("Support"));
builder.Services.Configure<Soovioo.Api.Support.SupportPlanOptions>(builder.Configuration.GetSection("SupportPlans"));
builder.Services.AddMemoryCache();
builder.Services.AddScoped<Soovioo.Api.Support.SupportPlanClient>();
builder.Services.AddScoped<Soovioo.Api.Support.IBackofficeTickets, Soovioo.Api.Support.BackofficeTickets>();
builder.Services.AddScoped<Soovioo.Api.Support.SupportTicketChanges>();
builder.Services.AddScoped<Soovioo.Api.Support.SupportKeys>();
builder.Services.Configure<Soovioo.Api.Backoffice.BackofficeOptions>(builder.Configuration.GetSection("Backoffice"));
// One client for the app's lifetime: it keeps the instance's token.
builder.Services.AddSingleton<Soovioo.Api.Backoffice.IBackofficeClient>(services => new Soovioo.Api.Backoffice.BackofficeClient(
    BackofficeHttp(), services.GetRequiredService<Microsoft.Extensions.Options.IOptions<Soovioo.Api.Backoffice.BackofficeOptions>>(),
    services.GetRequiredService<TimeProvider>(),
    new Soovioo.Api.Backoffice.BackofficeSecretStore(services.GetRequiredService<IServiceScopeFactory>())));
builder.Services.AddSingleton(services => new Soovioo.Api.Backoffice.BackofficeKeys(
    BackofficeHttp(), services.GetRequiredService<Soovioo.Api.Backoffice.IBackofficeClient>(),
    services.GetRequiredService<TimeProvider>(),
    services.GetRequiredService<ILogger<Soovioo.Api.Backoffice.BackofficeKeys>>()));
builder.Services.AddScoped<Soovioo.Api.Backoffice.InstanceStateReporter>();
builder.Services.AddScoped<Soovioo.Api.Backoffice.OutboxJob>();
builder.Services.AddScoped<Soovioo.Api.Backoffice.InstanceCommandProcessor>();
builder.Services.AddScoped<Soovioo.Api.Backoffice.SchoolCommands>();
builder.Services.AddScoped<UserInvitations>();
builder.Services.AddSingleton<Soovioo.Api.Backoffice.SchoolChangesReport>();
builder.Services.AddScoped<Soovioo.Api.Demo.DemoDataGenerator>();
builder.Services.AddScoped<Soovioo.Api.Demo.DemoSchoolPurger>();
builder.Services.AddScoped<Soovioo.Api.Retention.AccountEraser>();
builder.Services.AddScoped<Soovioo.Api.Retention.StudentEraser>();
builder.Services.AddScoped<Soovioo.Api.Retention.RetentionJob>();
builder.Services.AddScoped<Soovioo.Api.Retention.LeaveNotifier>();
builder.Services.AddScoped<Soovioo.Api.Retention.StaffLeaving>();
builder.Services.AddScoped<Soovioo.Api.Notifications.Notifier>();
builder.Services.AddScoped<Soovioo.Api.Notifications.NotificationDigestJob>();
builder.Services.AddScoped<Soovioo.Api.Notifications.PushJob>();
builder.Services.AddScoped<Soovioo.Api.Timetable.TimetableChangeNoticeJob>();
builder.Services.AddPush(builder.Configuration);
builder.Services.AddScoped<Soovioo.Api.Demo.DemoSchoolService>();
builder.Services.AddScoped<Soovioo.Api.ProductFeedback.FeedbackService>();

// Generating a demo school is the one anonymous request that costs real
// work (seconds of CPU, tens of thousands of rows) — limited per client IP
// (behind Caddy the forwarded one, see ASPNETCORE_FORWARDEDHEADERS_ENABLED).
var demoCreatesPerDay = builder.Configuration.GetValue("Demo:CreatePerIpPerDay", 5);
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy(Soovioo.Api.Demo.DemoController.CreateRateLimit, http =>
        System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(
            http.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
            {
                PermitLimit = demoCreatesPerDay,
                Window = TimeSpan.FromDays(1),
            }));
});

builder.Services.AddSignalR();
builder.Services.AddSingleton<Soovioo.Api.Live.LivePublisher>();
builder.Services.AddSingleton<Soovioo.Api.Live.LiveChanges>();
builder.Services.AddSingleton<Soovioo.Api.Support.SupportLiveness>();
builder.Services.AddScoped<Soovioo.Api.Support.SupportSessionIdleJob>();

builder.Services.AddDbContext<AppDbContext>((services, options) =>
    options.UseNpgsql(connectionString)
        .AddInterceptors(
            services.GetRequiredService<Soovioo.Api.Live.LiveChanges>(),
            services.GetRequiredService<Soovioo.Api.Backoffice.SchoolChangesReport>()));

builder.Services.AddHangfire(config =>
    config.UsePostgreSqlStorage(c => c.UseNpgsqlConnection(connectionString)));
builder.Services.AddHangfireServer();
builder.Services.AddHangfireServer(o =>
{
    o.ServerName = "timetable";
    o.Queues = [Soovioo.Api.Timetable.TimetableGenerationJob.Queue];
    o.WorkerCount = 1;
});

// SigningKey is deliberately NOT in appsettings.json — a real secret must
// never ship in source control. For local dev it's set once via
// `dotnet user-secrets set "Jwt:SigningKey" "..."` (see Poznámky k
// prostředí in ROADMAP.md); for any real deployment it must come from the
// environment or a secrets store (e.g. Jwt__SigningKey env var).
var jwtOptions = builder.Configuration.GetSection("Jwt").Get<JwtOptions>()
    ?? throw new InvalidOperationException("Missing Jwt configuration section.");
if (string.IsNullOrWhiteSpace(jwtOptions.SigningKey))
{
    throw new InvalidOperationException(
        "Jwt:SigningKey is not set. Run `dotnet user-secrets set \"Jwt:SigningKey\" \"<random 32+ char value>\"` " +
        "for local dev, or set the Jwt__SigningKey environment variable for a real deployment.");
}
builder.Services.Configure<JwtOptions>(builder.Configuration.GetSection("Jwt"));

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtOptions.Issuer,
            ValidAudience = jwtOptions.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtOptions.SigningKey)),
            // Access tokens live only 15 minutes (refresh tokens do the
            // long haul) — the default 5-minute skew would stretch that by a
            // third.
            ClockSkew = TimeSpan.FromSeconds(30),
        };
        // A browser can't put a header on a WebSocket (nor an EventSource),
        // so the live hub takes the token from the query string.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                if (context.HttpContext.Request.Path.StartsWithSegments(Soovioo.Api.Live.LiveHub.Path)
                    && context.Request.Query["access_token"] is [{ Length: > 0 } token])
                {
                    context.Token = token;
                }
                return Task.CompletedTask;
            },
        };
    });
builder.Services.AddAuthorization();

// Credentialed CORS: the web app's refresh token is an httpOnly cookie, so
// the auth endpoints are called withCredentials — which forbids a wildcard
// origin. Dev reflects any origin back (the dev server is also reached from
// a phone on the LAN by IP, not just http://localhost:4200), but ONLY while
// actually running in Development (gated below), so a deployment that
// forgets to set ASPNETCORE_ENVIRONMENT=Production doesn't silently inherit
// it. Even then a foreign page can't use the cookie: it's SameSite=Strict
// and refresh/logout also demand the X-Soovioo-Csrf header.
const string devCorsPolicy = "DevClients";
builder.Services.AddCors(options =>
    options.AddPolicy(devCorsPolicy, policy =>
        policy.SetIsOriginAllowed(_ => true)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

// Non-dev: explicit allow-list from config (Cors:AllowedOrigins), e.g. the
// school subdomains once a real domain exists. Unset = no CORS policy at
// all, i.e. cross-origin browser requests are rejected by default — fail
// closed rather than fail open while that topology isn't decided yet.
const string prodCorsPolicy = "ProdClients";
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? [];
builder.Services.AddCors(options =>
    options.AddPolicy(prodCorsPolicy, policy =>
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

var app = builder.Build();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
    LegacyMigrations.Adopt(db);
    db.Database.Migrate();
    RoleSeeder.Ensure(db);
    SeedReferenceData(db);
    TestSchoolSeed.Run(db, app.Configuration.GetSection("Seed").Get<SeedOptions>()?.DemoAccounts ?? false);
    Soovioo.Api.Support.SupportCarrier.EnsureAsync(db).GetAwaiter().GetResult();
    VariableSymbols.Backfill(db);
    BackfillSchoolIbans(db);
    BackfillMissingPersons(db);
    Soovioo.Api.Support.SupportLiveness.MarkAllDisconnected(db, TimeProvider.System.GetUtcNow());

    // First real Hangfire job in this codebase (Hangfire itself was already
    // wired up via AddHangfire/AddHangfireServer above) — generates each
    // recurring Payment's next installment once its due date arrives. Runs
    // with no HTTP context, hence PaymentRecipientGenerator's explicit
    // IgnoreQueryFilters()+SchoolId filtering instead of relying on the
    // normal per-request query filter. Uses the DI-resolved
    // IRecurringJobManager, not the static RecurringJob facade — the latter
    // reads JobStorage.Current, which isn't set yet this early (it's only
    // initialized once Hangfire's own hosted service starts with app.Run()).
    var recurringJobs = scope.ServiceProvider.GetRequiredService<IRecurringJobManager>();
    recurringJobs.AddOrUpdate<PaymentRecurringInstallmentsJob>(
        "payment-recurring-installments", job => job.RunAsync(), Cron.Daily);
    recurringJobs.AddOrUpdate<RefreshTokenCleanupJob>(
        "refresh-token-cleanup", job => job.RunAsync(), Cron.Daily);
    recurringJobs.AddOrUpdate<Soovioo.Api.Audit.AuditLogCleanupJob>(
        "audit-log-cleanup", job => job.RunAsync(), Cron.Daily);
    recurringJobs.AddOrUpdate<Soovioo.Api.Demo.DemoSchoolService>(
        "demo-schools-daily", service => service.RunDailyAsync(), Cron.Daily);
    recurringJobs.AddOrUpdate<Soovioo.Api.Retention.RetentionJob>(
        "retention-daily", job => job.RunAsync(), Cron.Daily);
    recurringJobs.AddOrUpdate<Soovioo.Api.Notifications.NotificationCleanupJob>(
        "notification-cleanup", job => job.RunAsync(), Cron.Daily);
    recurringJobs.RemoveIfExists("support-ticket-auto-close");
    recurringJobs.AddOrUpdate<Soovioo.Api.Support.SupportSessionIdleJob>(
        "support-session-idle", job => job.RunAsync(), Cron.Minutely);
    recurringJobs.AddOrUpdate<Soovioo.Api.Support.SupportChangeCleanupJob>(
        "support-change-cleanup", job => job.RunAsync(), Cron.Hourly);
    recurringJobs.AddOrUpdate<Soovioo.Api.Notifications.NotificationDigestJob>(
        "notification-digest", job => job.RunAsync(), "*/15 * * * *");
    recurringJobs.AddOrUpdate<Soovioo.Api.Notifications.PushJob>(
        "notification-push", job => job.RunAsync(), Cron.Minutely);
    recurringJobs.AddOrUpdate<Soovioo.Api.Timetable.TimetableChangeNoticeJob>(
        "timetable-change-notice", job => job.RunAsync(), Soovioo.Api.Timetable.TimetableChangeNoticeJob.Schedule,
        new RecurringJobOptions { TimeZone = SchoolClock.TimeZone });
    recurringJobs.AddOrUpdate<Soovioo.Api.Backoffice.InstanceStateReporter>(
        Soovioo.Api.Backoffice.InstanceStateReporter.RecurringJobId, reporter => reporter.ReportAsync(), Cron.Hourly);
    recurringJobs.AddOrUpdate<Soovioo.Api.Backoffice.OutboxJob>(
        Soovioo.Api.Backoffice.OutboxJob.RecurringJobId, job => job.RunAsync(), Cron.Minutely);
    if (scope.ServiceProvider.GetRequiredService<Soovioo.Api.Backoffice.IBackofficeClient>().Connection is not null)
    {
        scope.ServiceProvider.GetRequiredService<IBackgroundJobClient>()
            .Enqueue<Soovioo.Api.Backoffice.InstanceStateReporter>(reporter => reporter.ReportAsync());
    }
}

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

Soovioo.Api.Backoffice.InternalApi.UseInternalPortSeparation(app);
app.UseHttpsRedirection();

app.UseCors(app.Environment.IsDevelopment() ? devCorsPolicy : prodCorsPolicy);

app.UseAuthentication();
app.UseMiddleware<Soovioo.Api.Support.SupportSessionGuardMiddleware>();
app.UseAuthorization();
app.UseRateLimiter();
app.UseMiddleware<Soovioo.Api.Audit.AuditMiddleware>();

app.MapControllers();
app.MapHub<Soovioo.Api.Live.LiveHub>(Soovioo.Api.Live.LiveHub.Path)
    .WithMetadata(new Soovioo.Api.Audit.NoAuditAttribute());

app.MapHangfireDashboard();
Soovioo.Api.Backoffice.InternalApi.MapInternalApi(app);

// The command line instead of the server, after the database is up to date.
if (Soovioo.Api.Backoffice.SchoolCli.IsCommand(args))
{
    return await Soovioo.Api.Backoffice.SchoolCli.RunAsync(app.Services, args);
}

app.Run();
return 0;

static HttpClient BackofficeHttp() =>
    new(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }) { Timeout = TimeSpan.FromSeconds(10) };

// Countries/Districts/Municipalities are global matrika reference data
// (RAST/RAOR/RAUJ), extracted from MŠMT's own published codelist workbook —
// see ROADMAP.md for provenance. At 6400+ municipality rows, these go
// through a plain CSV-at-startup load rather than EF migration HasData
// (which would bloat the migration file enormously). Districts must be
// inserted before municipalities (FK), hence the separate SaveChanges calls.
static void SeedReferenceData(AppDbContext db)
{
    if (db.Countries.Any())
    {
        return;
    }

    var seedDir = Path.Combine(AppContext.BaseDirectory, "Data", "Seed");

    db.Countries.AddRange(ReadCsvDataRows(Path.Combine(seedDir, "countries.csv"))
        .Select(r => new Country { Code = r[0], Name = r[1] }));
    db.SaveChanges();

    db.Districts.AddRange(ReadCsvDataRows(Path.Combine(seedDir, "districts.csv"))
        .Select(r => new District { Code = r[0], Name = NormalizeName(r[1]) }));
    db.SaveChanges();

    db.Municipalities.AddRange(ReadCsvDataRows(Path.Combine(seedDir, "municipalities.csv"))
        .Select(r => new Municipality { Code = r[0], Name = r[1], DistrictCode = r[2] }));
    db.SaveChanges();
}

// Every school's account has a Person (name, contacts) — accounts created
// by code paths that didn't make one get one named after the username.
static void BackfillMissingPersons(AppDbContext db)
{
    var users = db.Users.IgnoreQueryFilters()
        .Where(u => !db.Persons.IgnoreQueryFilters().Any(p => p.UserId == u.Id))
        .ToList();
    foreach (var user in users)
    {
        db.Persons.Add(new Person { UserId = user.Id, LastName = user.Username, SchoolId = user.SchoolId });
    }
    if (users.Count > 0)
    {
        db.SaveChanges();
    }
}

// School bank accounts are stored as compact IBANs since the IBAN
// conversion (MySchoolController.SetBankAccount) — convert older values
// typed in the Czech format or with spaces; leave unconvertible ones as is.
static void BackfillSchoolIbans(AppDbContext db)
{
    // The schools tracked since RoleSeeder may be stale: another process (the
    // API next to a command line run) can have given one a bank account since.
    db.ChangeTracker.Clear();
    var schools = db.Schools.Where(s => s.BankAccountNumber != null).ToList();
    var changed = false;
    foreach (var school in schools)
    {
        var (iban, _) = BankAccounts.ToIban(school.BankAccountNumber!);
        if (iban is not null && iban != school.BankAccountNumber)
        {
            school.BankAccountNumber = iban;
            changed = true;
        }
    }
    if (changed)
    {
        db.SaveChanges();
    }
}

static string NormalizeName(string name) => name.Replace('\n', ' ').Replace('\r', ' ').Trim();

// Minimal RFC4180-ish CSV reader: the source file has a couple of fields
// with embedded commas and one with an embedded newline (quoted), which a
// naive line-and-Split(',') read silently mangles — this handles quotes,
// "" escapes, and quoted embedded newlines correctly. Returns data rows
// only (header row skipped).
static List<string[]> ReadCsvDataRows(string path)
{
    var text = File.ReadAllText(path, Encoding.UTF8);
    var rows = new List<string[]>();
    var fields = new List<string>();
    var field = new StringBuilder();
    var inQuotes = false;

    void EndField()
    {
        fields.Add(field.ToString());
        field.Clear();
    }

    void EndRow()
    {
        EndField();
        rows.Add(fields.ToArray());
        fields.Clear();
    }

    var i = 0;
    while (i < text.Length)
    {
        var c = text[i];
        if (inQuotes)
        {
            if (c == '"')
            {
                if (i + 1 < text.Length && text[i + 1] == '"')
                {
                    field.Append('"');
                    i += 2;
                    continue;
                }

                inQuotes = false;
                i++;
                continue;
            }

            field.Append(c);
            i++;
            continue;
        }

        switch (c)
        {
            case '"':
                inQuotes = true;
                i++;
                break;
            case ',':
                EndField();
                i++;
                break;
            case '\r':
                i++;
                break;
            case '\n':
                EndRow();
                i++;
                break;
            default:
                field.Append(c);
                i++;
                break;
        }
    }

    if (field.Length > 0 || fields.Count > 0)
    {
        EndRow();
    }

    return rows.Skip(1).Where(r => r.Length > 1 && r.Any(f => f.Length > 0)).ToList();
}

/// <summary>Bound from the <c>Seed</c> config section — what
/// <see cref="TestSchoolSeed"/> creates on an empty database.</summary>
class SeedOptions
{
    /// <summary>Demo accounts admin/ucitel/rodic/zak with
    /// "&lt;username&gt;123" passwords. On only in appsettings.Development.json.</summary>
    public bool DemoAccounts { get; set; }
}
