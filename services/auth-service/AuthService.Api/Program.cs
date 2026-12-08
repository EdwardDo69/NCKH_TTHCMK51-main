using System.Reflection;
using AuthService.Api.Community;
using AuthService.Api.Data;
using AuthService.Api.Endpoints;
using AuthService.Api.Services;
using AuthService.Api.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Data;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.HealthChecks;
using Shared.Infrastructure.Observability;
using Shared.Infrastructure.Validation;

var builder = WebApplication.CreateBuilder(args);

builder.AddSharedObservability("auth-service");

var connectionString = builder.Configuration.GetConnectionString("AuthDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:AuthDb configuration.");

builder.Services.AddDbContext<AuthDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddSharedHealthChecksSqlServer(connectionString);

builder.Services.AddSharedJwtAuthentication(builder.Configuration);
builder.Services.AddSharedJwtIssuer();
builder.Services.AddSharedCors(builder.Configuration);
builder.Services.AddSharedValidation(Assembly.GetExecutingAssembly());
builder.Services.AddInternalServiceAuth(builder.Configuration);

builder.Services.AddScoped<IAuthService, AuthServiceImpl>();
builder.Services.AddScoped<IKhoaLopService, KhoaLopService>();
builder.Services.AddScoped<CommunityService>();

// Avatar và tệp cộng đồng có giới hạn 5 MB. Chừa thêm chỗ cho dữ liệu biểu mẫu multipart.
builder.Services.Configure<CloudinaryOptions>(builder.Configuration.GetSection(CloudinaryOptions.SectionName));
builder.Services.AddSingleton<LocalAvatarStorage>();
builder.Services.AddScoped<CloudinaryAvatarStorage>();
builder.Services.AddScoped<IAvatarStorage, AvatarStorage>();
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 6_000_000);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 6_000_000);

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseSharedMiddleware();
app.UseAuthentication();
app.UseAuthorization();

app.MapAuthEndpoints();
app.MapGet("/api/v1/auth/avatars/{name}", (string name, HttpContext context, LocalAvatarStorage storage) =>
{
    if (storage.Open(name) is not { } avatar) return Results.NotFound();
    context.Response.Headers.XContentTypeOptions = "nosniff";
    return Results.File(avatar.Stream, avatar.ContentType);
}).AllowAnonymous();
app.MapKhoaLopEndpoints();
app.MapCommunityEndpoints();
app.MapSharedHealthChecks();

var autoMigrate = builder.Configuration.GetValue("Database:AutoMigrate", app.Environment.IsDevelopment());
if (autoMigrate)
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
    await DatabaseInitializer.MigrateWithRetryAsync(db, app.Logger);

    if (builder.Configuration.GetValue<bool>("Seed:Enabled"))
    {
        await DemoDataSeeder.SeedAsync(db);
    }
}

app.Run();

public partial class Program;
