using System.Text.Json.Serialization;
using ClinicBook.Api.Data;
using ClinicBook.Api.Features.Auth;
using ClinicBook.Api.Features.Availability;
using ClinicBook.Api.Features.Bookings;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.Api.Features.Services;
using ClinicBook.Api.Features.Users;
using ClinicBook.Api.Infrastructure;
using ClinicBook.Api.Infrastructure.Auth;
using ClinicBook.Api.Infrastructure.Notifications;
using Microsoft.EntityFrameworkCore;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);

// Structured logging; levels and sinks come from the "Serilog" section of configuration.
builder.Services.AddSerilog((services, logger) => logger
    .ReadFrom.Configuration(builder.Configuration)
    .ReadFrom.Services(services)
    .Enrich.FromLogContext());

var connectionString = builder.Configuration.GetConnectionString("ClinicDb")
    ?? throw new InvalidOperationException(
        "Connection string 'ClinicDb' is missing. Set ConnectionStrings__ClinicDb (see README).");

builder.Services.AddDbContext<ClinicDbContext>(options => options.UseMySQL(connectionString));
builder.Services.AddHostedService<DatabaseInitializer>();

// A single clock for the whole app, so tests can control time.
builder.Services.AddSingleton(TimeProvider.System);

// Every error response uses the RFC 9457 ProblemDetails format.
builder.Services.AddProblemDetails();
builder.Services.AddExceptionHandler<DomainValidationExceptionHandler>();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddValidation();
builder.Services.AddOpenApi(options => options.AddDocumentTransformer<BearerSecuritySchemeTransformer>());
builder.Services.AddClinicHealthChecks();
builder.Services.AddClinicAuth();
builder.Services.AddClinicSettings();
builder.Services.AddOptions<BookingOptions>()
    .BindConfiguration(BookingOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddScoped<AvailabilityService>();
builder.Services.AddClinicNotifications();

var app = builder.Build();

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseSerilogRequestLogging();

app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
    app.MapScalarApiReference(); // interactive API docs at /scalar
}

app.MapClinicHealthChecks();
app.MapAuthEndpoints();
app.MapUserEndpoints();
app.MapServiceEndpoints();
app.MapPractitionerEndpoints();
app.MapScheduleEndpoints();
app.MapAvailabilityEndpoints();
app.MapBookingEndpoints();

app.Run();

// Exposes the implicit Program class to WebApplicationFactory in the integration tests.
public partial class Program;
