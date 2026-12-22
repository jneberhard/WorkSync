using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using System.Threading.RateLimiting;
using WorkSync.Components;
using WorkSync.Components.Account;
using WorkSync.Data;
using WorkSync.Services;

var builder = WebApplication.CreateBuilder(args);

builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } port)
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<IdentityRedirectManager>();
builder.Services.AddScoped<AuthenticationStateProvider, IdentityRevalidatingAuthenticationStateProvider>();
builder.Services.AddHttpClient<IContactNotificationService, ResendContactNotificationService>(
    client =>
    {
        client.BaseAddress = new Uri("https://api.resend.com/");
        client.Timeout = TimeSpan.FromSeconds(10);
    });

builder.Services.AddAuthentication(options =>
    {
        options.DefaultScheme = IdentityConstants.ApplicationScheme;
        options.DefaultSignInScheme = IdentityConstants.ExternalScheme;
    })
    .AddIdentityCookies();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "text/plain; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "Too many requests. Please wait before trying again.",
            cancellationToken);
    };
    options.AddPolicy("public-forms", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(10),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
    options.AddPolicy("authentication", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 20,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0,
                AutoReplenishment = true
            }));
});

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection")
    ?? throw new InvalidOperationException(
        "A PostgreSQL connection string is required. Set ConnectionStrings__DefaultConnection.");

builder.Services.AddScoped<ActivityAuditInterceptor>();
builder.Services.AddDbContextFactory<ApplicationDbContext>((services, options) =>
    options.UseNpgsql(connectionString, npgsql => npgsql.EnableRetryOnFailure())
        .AddInterceptors(services.GetRequiredService<ActivityAuditInterceptor>()), ServiceLifetime.Scoped);

// Persist cookie-encryption keys in PostgreSQL so every stateless production
// instance can read authentication cookies issued by another instance.
builder.Services.AddDataProtection()
    .SetApplicationName("WorkSync")
    .PersistKeysToDbContext<ApplicationDbContext>();

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders =
        ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.ForwardLimit = 1;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

builder.Services.AddDatabaseDeveloperPageExceptionFilter();

builder.Services.AddIdentityCore<ApplicationUser>(options =>
    {
        options.SignIn.RequireConfirmedAccount = true;
        options.User.RequireUniqueEmail = true;
        options.Password.RequiredLength = 8;
        options.Password.RequiredUniqueChars = 4;
        options.Lockout.AllowedForNewUsers = true;
        options.Lockout.MaxFailedAccessAttempts = 5;
        options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        options.Stores.SchemaVersion = IdentitySchemaVersions.Version3;
    })
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddSignInManager()
    .AddClaimsPrincipalFactory<TenantClaimsPrincipalFactory>()
    .AddDefaultTokenProviders();

builder.Services.ConfigureApplicationCookie(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Lax;
    options.ExpireTimeSpan = TimeSpan.FromHours(8);
    options.SlidingExpiration = true;
});

builder.Services.AddAntiforgery(options =>
{
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    options.Cookie.SameSite = SameSiteMode.Strict;
});

builder.Services.Configure<SecurityStampValidatorOptions>(options =>
    options.ValidationInterval = TimeSpan.FromMinutes(1));

builder.Services.AddSingleton<IEmailSender<ApplicationUser>, IdentityNoOpEmailSender>();

builder.Services.AddScoped<WorkSyncService>();
builder.Services.AddScoped<PersonalWorkService>();
builder.Services.AddScoped<MeetingService>();
builder.Services.AddScoped<ReminderService>();
builder.Services.AddScoped<ActivityHistoryService>();
builder.Services.AddScoped<WorkspaceOptionsService>();
builder.Services.AddScoped<CalendarExportService>();

var app = builder.Build();

app.UseForwardedHeaders();

// Configure the HTTP request pipeline.
if (app.Environment.IsDevelopment())
{
    app.UseMigrationsEndPoint();
}
else
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
app.UseHttpsRedirection();

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;
    headers["X-Content-Type-Options"] = "nosniff";
    headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    headers["Permissions-Policy"] =
        "camera=(), microphone=(), geolocation=(), payment=(), usb=()";
    headers["Cross-Origin-Opener-Policy"] = "same-origin";
    headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "base-uri 'self'; object-src 'none'; frame-ancestors 'none'; " +
        "form-action 'self'; img-src 'self' data:; " +
        "script-src 'self'; " +
        "style-src 'self' 'unsafe-inline' https://cdn.jsdelivr.net; " +
        "font-src 'self' https://cdn.jsdelivr.net data:; " +
        "connect-src 'self' ws: wss:;";

    await next();
});

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

// The publish target copies the Blazor runtime outside the underscore-prefixed
// directory because Vercel does not expose /_framework reliably.
app.MapGet("/blazor.web.js", (IWebHostEnvironment environment) =>
    Results.File(
        Path.Combine(environment.WebRootPath, "blazor.web.js"),
        "text/javascript; charset=utf-8"));

// Add additional endpoints required by the Identity /Account Razor components.
app.MapAdditionalIdentityEndpoints();

app.MapPost("/Account/RequestTenant", async (
    [FromForm] string companyName,
    [FromForm] string firstName,
    [FromForm] string lastName,
    [FromForm] string adminEmail,
    [FromForm] string password,
    [FromForm] string confirmPassword,
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager) =>
{
    companyName = companyName.Trim();
    firstName = firstName.Trim();
    lastName = lastName.Trim();
    adminEmail = adminEmail.Trim().ToLowerInvariant();

    if (string.IsNullOrWhiteSpace(companyName) ||
        companyName.Length > 120 ||
        string.IsNullOrWhiteSpace(firstName) ||
        firstName.Length > 50 ||
        string.IsNullOrWhiteSpace(lastName) ||
        lastName.Length > 50 ||
        adminEmail.Length > 256 ||
        !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(adminEmail))
    {
        return RequestTenantRedirect(
            "Enter a company name, administrator name, and valid email.");
    }

    if (password != confirmPassword)
    {
        return RequestTenantRedirect("The password and confirmation password do not match.");
    }

    var existingRequest = await db.TenantRequests.SingleOrDefaultAsync(request =>
        !request.IsApproved && request.AdminEmail == adminEmail);
    var alreadyExists =
        await userManager.FindByEmailAsync(adminEmail) is not null ||
        await db.Tenants.AnyAsync(tenant => tenant.AdminEmail == adminEmail) ||
        !string.IsNullOrEmpty(existingRequest?.AdminUserId);

    if (alreadyExists)
    {
        return RequestTenantRedirect(
            "If this email is eligible and no request already exists, the tenant request will be submitted for review.");
    }

    var adminUser = new ApplicationUser
    {
        UserName = adminEmail,
        Email = adminEmail,
        FirstName = firstName,
        LastName = lastName,
        IsApproved = false,
        EmailConfirmed = false,
        TenantId = null
    };

    var createResult = await userManager.CreateAsync(adminUser, password);
    if (!createResult.Succeeded)
    {
        return RequestTenantRedirect(
            string.Join(" ", createResult.Errors.Select(error => error.Description)));
    }

    try
    {
        if (existingRequest is null)
        {
            db.TenantRequests.Add(new TenantRequest
            {
                CompanyName = companyName,
                AdminEmail = adminEmail,
                AdminUserId = adminUser.Id
            });
        }
        else
        {
            // Upgrade a request created before administrator credentials were required.
            existingRequest.CompanyName = companyName;
            existingRequest.AdminUserId = adminUser.Id;
        }
        await db.SaveChangesAsync();
    }
    catch
    {
        await userManager.DeleteAsync(adminUser);
        throw;
    }

    return RequestTenantRedirect(
        "Your administrator account and tenant request were submitted. You can sign in after the super user approves them.");
}).RequireRateLimiting("public-forms");

app.MapPost("/Contact/Submit", async (
    [FromForm] string name,
    [FromForm] string email,
    [FromForm] string? company,
    [FromForm] string subject,
    [FromForm] string message,
    [FromForm] string? privacyAccepted,
    [FromForm] string? website,
    ClaimsPrincipal principal,
    ApplicationDbContext db,
    IContactNotificationService notificationService,
    CancellationToken cancellationToken) =>
{
    name = CleanSingleLine(name);
    email = email.Trim().ToLowerInvariant();
    company = CleanSingleLine(company ?? "");
    subject = CleanSingleLine(subject);
    message = message.Trim();

    // Silently accept bot submissions that fill the hidden honeypot field.
    if (!string.IsNullOrWhiteSpace(website))
    {
        return ContactRedirect(
            "Thank you. Your message has been received.", true);
    }

    var emailIsValid =
        new System.ComponentModel.DataAnnotations.EmailAddressAttribute()
            .IsValid(email);
    if (name.Length is < 1 or > 100 ||
        !emailIsValid ||
        email.Length > 256 ||
        company.Length > 120 ||
        subject.Length is < 1 or > 120 ||
        message.Length is < 10 or > 2000 ||
        !string.Equals(privacyAccepted, "true", StringComparison.OrdinalIgnoreCase))
    {
        return ContactRedirect(
            "Please complete every required field, accept the privacy notice, and keep the message between 10 and 2,000 characters.",
            false);
    }

    int? tenantId = int.TryParse(
        principal.FindFirst("tenant_id")?.Value,
        out var parsedTenantId)
            ? parsedTenantId
            : null;

    var contactMessage = new ContactMessage
    {
        Name = name,
        Email = email,
        Company = company,
        Subject = subject,
        Message = message,
        TenantId = tenantId
    };
    db.ContactMessages.Add(contactMessage);
    await db.SaveChangesAsync(cancellationToken);

    var notificationSent = await notificationService.SendAsync(
        contactMessage,
        cancellationToken);

    return ContactRedirect(notificationSent
        ? "Thank you. Your message has been received and WorkSync support has been notified."
        : "Thank you. Your message was saved in the WorkSync Contact Inbox. Email notification is temporarily unavailable.",
        true);
}).RequireRateLimiting("public-forms");

app.MapPost("/SuperAdmin/ApproveTenant", async (
    [FromForm] int requestId,
    IDbContextFactory<ApplicationDbContext> dbFactory) =>
{
    await using var strategyDb = await dbFactory.CreateDbContextAsync();
    var strategy = strategyDb.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync<IResult>(async () =>
    {
        await using var db = await dbFactory.CreateDbContextAsync();

        var request = await db.TenantRequests
            .SingleOrDefaultAsync(item => item.Id == requestId);
        if (request is null || request.IsApproved)
        {
            return TenantManagementRedirect("The tenant request was not found.", false);
        }

        var adminUser = await db.Users
            .SingleOrDefaultAsync(user => user.Id == request.AdminUserId);
        if (adminUser is null ||
            !string.Equals(adminUser.Email, request.AdminEmail, StringComparison.OrdinalIgnoreCase))
        {
            return TenantManagementRedirect(
                "The pending administrator account is missing. Submit a new tenant request.", false);
        }

        var adminRole = await db.Roles
            .SingleOrDefaultAsync(role => role.NormalizedName == "ADMIN");
        if (adminRole is null)
        {
            return TenantManagementRedirect(
                "The Admin role is not configured. Tenant approval cannot continue.", false);
        }

        int tenantId;
        do
        {
            tenantId = RandomNumberGenerator.GetInt32(100000, 1000000);
        }
        while (await db.Tenants.AnyAsync(tenant => tenant.Id == tenantId));

        await using var transaction = await db.Database.BeginTransactionAsync();
        var approvedAtUtc = DateTime.UtcNow;

        db.Tenants.Add(new Tenant
        {
            Id = tenantId,
            Name = request.CompanyName,
            AdminEmail = request.AdminEmail,
            IsApproved = true,
            IsActive = true,
            ApprovedAtUtc = approvedAtUtc
        });

        adminUser.TenantId = tenantId;
        adminUser.IsApproved = true;
        adminUser.EmailConfirmed = true;

        var hasAdminRole = await db.UserRoles.AnyAsync(userRole =>
            userRole.UserId == adminUser.Id && userRole.RoleId == adminRole.Id);
        if (!hasAdminRole)
        {
            db.UserRoles.Add(new IdentityUserRole<string>
            {
                UserId = adminUser.Id,
                RoleId = adminRole.Id
            });
        }

        request.IsApproved = true;
        request.ApprovedAtUtc = approvedAtUtc;
        request.AssignedTenantId = tenantId;

        await db.SaveChangesAsync();
        await transaction.CommitAsync();

        return TenantManagementRedirect(
            $"Activated {request.CompanyName} with tenant ID {tenantId} and approved {request.AdminEmail} as Admin.",
            true);
    });
}).RequireAuthorization(policy => policy.RequireRole("SuperUser"));

app.MapPost("/SuperAdmin/SetTenantArchived", async (
    [FromForm] int tenantId,
    [FromForm] bool archive,
    ApplicationDbContext db,
    UserManager<ApplicationUser> userManager) =>
{
    var tenant = await db.Tenants.SingleOrDefaultAsync(item => item.Id == tenantId);
    if (tenant is null)
    {
        return TenantManagementRedirect("The tenant was not found.", false);
    }

    if (tenant.IsActive == !archive)
    {
        return TenantManagementRedirect(
            $"{tenant.Name} is already {(archive ? "archived" : "active")}.",
            true);
    }

    if (archive)
    {
        var tenantUsers = await db.Users
            .Where(user => user.TenantId == tenantId)
            .ToListAsync();
        foreach (var user in tenantUsers)
        {
            var stampResult = await userManager.UpdateSecurityStampAsync(user);
            if (!stampResult.Succeeded)
            {
                return TenantManagementRedirect(
                    $"Could not archive {tenant.Name}. " +
                    string.Join(" ", stampResult.Errors.Select(error => error.Description)),
                    false);
            }
        }
    }

    tenant.IsActive = !archive;
    tenant.ArchivedAtUtc = archive ? DateTime.UtcNow : null;
    await db.SaveChangesAsync();

    return TenantManagementRedirect(
        archive
            ? $"Archived {tenant.Name} ({tenant.Id}). All users are blocked, and all workspace data was preserved."
            : $"Restored {tenant.Name} ({tenant.Id}). Its users can sign in again with all workspace data intact.",
        true);
}).RequireAuthorization(policy => policy.RequireRole("SuperUser"));

app.MapPost("/SuperAdmin/RemoveTenant", async (
    [FromForm] int tenantId,
    [FromForm] string tenantIdConfirmation,
    IDbContextFactory<ApplicationDbContext> dbFactory) =>
{
    if (!int.TryParse(tenantIdConfirmation, out var confirmedTenantId) ||
        confirmedTenantId != tenantId)
    {
        return TenantManagementRedirect(
            "Tenant removal was cancelled because the confirmation ID did not match.", false);
    }

    await using var strategyDb = await dbFactory.CreateDbContextAsync();
    var strategy = strategyDb.Database.CreateExecutionStrategy();

    return await strategy.ExecuteAsync<IResult>(async () =>
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var tenant = await db.Tenants.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == tenantId);
        if (tenant is null)
        {
            return TenantManagementRedirect("The tenant was not found.", false);
        }

        await using var transaction = await db.Database.BeginTransactionAsync();
        await db.Workorders.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Assignments.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.FollowUpItems.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Members.Where(item => item.TenantId == tenantId).ExecuteDeleteAsync();
        await db.Users.Where(user => user.TenantId == tenantId).ExecuteDeleteAsync();
        await db.TenantRequests
            .Where(request => request.AssignedTenantId == tenantId)
            .ExecuteDeleteAsync();
        await db.Tenants.Where(item => item.Id == tenantId).ExecuteDeleteAsync();
        await transaction.CommitAsync();

        return TenantManagementRedirect(
            $"Removed tenant {tenant.Name} ({tenant.Id}) and all of its users and workspace data.",
            true);
    });
}).RequireAuthorization(policy => policy.RequireRole("SuperUser"));

app.MapPost("/Admin/ApproveUser", async (
    [FromForm] string userId,
    [FromForm] string role,
    ClaimsPrincipal currentPrincipal,
    UserManager<ApplicationUser> userManager,
    RoleManager<IdentityRole> roleManager,
    ApplicationDbContext db) =>
{
    static IResult RedirectWithMessage(string message, bool succeeded)
    {
        var query = QueryString.Create(
        [
            new KeyValuePair<string, string?>("approvalMessage", message),
            new KeyValuePair<string, string?>("approvalSucceeded", succeeded.ToString())
        ]);

        return Results.LocalRedirect($"/Admin/ManageUsers{query}");
    }

    if (role is not ("Admin" or "Leader" or "Viewer"))
    {
        return RedirectWithMessage("The selected role is invalid.", false);
    }

    TenantAccess.Access access;
    try
    {
        access = await TenantAccess.RequireAsync(db, currentPrincipal, "Admin");
    }
    catch (UnauthorizedAccessException)
    {
        return Results.Forbid();
    }

    var user = await userManager.FindByIdAsync(userId);
    if (user is null || user.TenantId != access.TenantId || user.IsApproved)
    {
        return RedirectWithMessage("The pending account could not be found in your tenant.", false);
    }

    if (!await roleManager.RoleExistsAsync(role))
    {
        return RedirectWithMessage($"The '{role}' role is not configured.", false);
    }

    if (!await userManager.IsInRoleAsync(user, role))
    {
        var roleResult = await userManager.AddToRoleAsync(user, role);

        if (!roleResult.Succeeded)
        {
            return RedirectWithMessage(
                string.Join(" ", roleResult.Errors.Select(error => error.Description)),
                false);
        }
    }

    user.IsApproved = true;
    var updateResult = await userManager.UpdateAsync(user);

    if (!updateResult.Succeeded)
    {
        return RedirectWithMessage(
            string.Join(" ", updateResult.Errors.Select(error => error.Description)),
            false);
    }

    return RedirectWithMessage(
        $"Successfully approved account access for {user.Email} as '{role}'.",
        true);
}).RequireAuthorization(policy => policy.RequireRole("Admin"));

static IResult TenantManagementRedirect(string message, bool succeeded)
{
    var query = QueryString.Create(
    [
        new KeyValuePair<string, string?>("message", message),
        new KeyValuePair<string, string?>("succeeded", succeeded.ToString())
    ]);
    return Results.LocalRedirect($"/SuperAdmin/Tenants{query}");
}

static IResult RequestTenantRedirect(string message)
{
    var query = QueryString.Create("message", message);
    return Results.LocalRedirect($"/Account/RequestTenant{query}");
}

static IResult ContactRedirect(string message, bool succeeded)
{
    var query = QueryString.Create(
    [
        new KeyValuePair<string, string?>("message", message),
        new KeyValuePair<string, string?>("succeeded", succeeded.ToString())
    ]);
    return Results.LocalRedirect($"/contact{query}");
}

static string CleanSingleLine(string value) =>
    string.Join(
        ' ',
        value.Split(
            ['\r', '\n'],
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        .Trim();

using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
    await IdentitySeedData.SeedRolesAndUsersAsync(scope.ServiceProvider);
}



app.MapGet("/assignments/calendar/{id:int}", async (
    int id,
    WorkSyncService workSyncService,
    CalendarExportService calendarService) =>
{
    var assignment = await workSyncService.GetAssignmentByIdAsync(id);

    if (assignment is null)
    {
        return Results.NotFound();
    }

    var calendarContent =
        calendarService.CreateAssignmentCalendarFile(assignment);

    var fileName =
        $"WorkSync-Assignment-{assignment.Id}.ics";

    return Results.File(
        System.Text.Encoding.UTF8.GetBytes(calendarContent),
        "text/calendar",
        fileName);
}).RequireAuthorization(policy => policy.RequireRole("Admin", "Leader"));

app.Run();
