using System.Reflection;
using ContentService.Api.Data;
using ContentService.Api.Endpoints;
using ContentService.Api.Services;
using ContentService.Api.Storage;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.EntityFrameworkCore;
using Shared.Infrastructure.Auth;
using Shared.Infrastructure.Data;
using Shared.Infrastructure.Extensions;
using Shared.Infrastructure.HealthChecks;
using Shared.Infrastructure.Observability;
using Shared.Infrastructure.Validation;

var builder = WebApplication.CreateBuilder(args);

builder.AddSharedObservability("content-service");

var connectionString = builder.Configuration.GetConnectionString("ContentDb")
    ?? throw new InvalidOperationException("Missing ConnectionStrings:ContentDb configuration.");

builder.Services.AddDbContext<ContentDbContext>(options => options.UseSqlServer(connectionString));
builder.Services.AddSharedHealthChecksSqlServer(connectionString);

builder.Services.AddSharedJwtAuthentication(builder.Configuration);
builder.Services.AddSharedCors(builder.Configuration);
builder.Services.AddSharedValidation(Assembly.GetExecutingAssembly());

builder.Services.AddScoped<IMaterialService, MaterialService>();

builder.Services.Configure<LocalFileStorageOptions>(builder.Configuration.GetSection("Storage"));
builder.Services.AddSingleton<LocalFileStorage>();
builder.Services.AddScoped<IFileStorage>(services => services.GetRequiredService<LocalFileStorage>());

// Default Kestrel body limit (~28.6MB) is smaller than the 50MB the upload endpoint allows.
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 60_000_000);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 60_000_000);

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

app.MapMaterialEndpoints();
// PDF viewers and links cannot attach the application's JWT header. As with the previous
// Cloudinary links, files are accessible to anyone holding their randomly generated URL.
app.MapGet("/api/v1/content/files/{fileName}", (string fileName, LocalFileStorage storage) =>
{
    var path = storage.GetFilePath(fileName);
    return path is not null && File.Exists(path)
        ? (IResult)Results.File(path, "application/pdf", enableRangeProcessing: true)
        : Results.NotFound();
}).AllowAnonymous();
app.MapSharedHealthChecks();

if (builder.Configuration.GetValue("Database:AutoMigrate", app.Environment.IsDevelopment()))
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<ContentDbContext>();
    await DatabaseInitializer.MigrateWithRetryAsync(db, app.Logger);
}

app.Run();

public partial class Program;
