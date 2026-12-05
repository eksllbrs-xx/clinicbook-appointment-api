using System.ComponentModel.DataAnnotations;
using ClinicBook.Domain.Scheduling;
using Microsoft.Extensions.Options;

namespace ClinicBook.Api.Infrastructure;

/// <summary>Clinic-wide settings, bound from the "Clinic" configuration section.</summary>
public sealed class ClinicOptions
{
    public const string SectionName = "Clinic";

    /// <summary>IANA time-zone id used for working hours and time off, e.g. "Asia/Manila".</summary>
    [Required]
    public string TimeZoneId { get; set; } = "Asia/Manila";
}

public static class ClinicServiceCollectionExtensions
{
    public static IServiceCollection AddClinicSettings(this IServiceCollection services)
    {
        services.AddOptions<ClinicOptions>()
            .BindConfiguration(ClinicOptions.SectionName)
            .ValidateDataAnnotations()
            .Validate(o => TimeZoneInfo.TryFindSystemTimeZoneById(o.TimeZoneId, out _),
                "Clinic:TimeZoneId is not a known time zone on this machine.")
            .ValidateOnStart();

        services.AddSingleton(sp => new ClinicTimeZone(sp.GetRequiredService<IOptions<ClinicOptions>>().Value.TimeZoneId));
        return services;
    }
}
