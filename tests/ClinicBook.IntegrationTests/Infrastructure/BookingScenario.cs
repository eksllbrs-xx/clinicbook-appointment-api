using System.Net.Http.Json;
using ClinicBook.Api.Features.Availability;
using ClinicBook.Api.Features.Bookings;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.Api.Features.Services;

namespace ClinicBook.IntegrationTests.Infrastructure;

/// <summary>
/// A ready-made clinic: one service and one practitioner who works 09:00–12:00 (Manila time) every day.
/// </summary>
internal sealed class BookingScenario
{
    private static readonly TimeZoneInfo Manila = TimeZoneInfo.FindSystemTimeZoneById("Asia/Manila");

    private BookingScenario(ClinicApiFactory factory, HttpClient admin, ServiceResponse service,
        PractitionerResponse practitioner, HttpClient practitionerClient)
    {
        Factory = factory;
        Admin = admin;
        Service = service;
        Practitioner = practitioner;
        PractitionerClient = practitionerClient;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public ClinicApiFactory Factory { get; }

    public HttpClient Admin { get; }

    public ServiceResponse Service { get; }

    public PractitionerResponse Practitioner { get; }

    public HttpClient PractitionerClient { get; }

    /// <summary>Three days from "now" in the clinic's calendar: past the lead time, inside the horizon.</summary>
    public DateOnly Day => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTimeFromUtc(Factory.Time.GetUtcNow().UtcDateTime, Manila)).AddDays(3);

    public static async Task<BookingScenario> CreateAsync(ClinicApiFactory factory, int durationMinutes = 30)
    {
        var admin = await factory.CreateAdminClientAsync();
        var service = await admin.CreateServiceAsync(durationMinutes: durationMinutes);
        var (practitioner, client) = await factory.CreatePractitionerAsync(admin, service.Id);

        var everyDay = Enum.GetValues<DayOfWeek>()
            .Select(d => new WorkingHoursItem(d, new TimeOnly(9, 0), new TimeOnly(12, 0)))
            .ToList();
        (await client.PutAsJsonAsync($"/api/practitioners/{practitioner.Id}/working-hours",
            new WorkingHoursRequest(everyDay), Ct)).EnsureSuccessStatusCode();

        return new BookingScenario(factory, admin, service, practitioner, client);
    }

    /// <summary>UTC instant of a local clock time on <see cref="Day"/> (or another day).</summary>
    public DateTime Utc(int hour, int minute = 0, DateOnly? day = null) =>
        TimeZoneInfo.ConvertTimeToUtc((day ?? Day).ToDateTime(new TimeOnly(hour, minute)), Manila);

    public async Task<HttpClient> NewPatientAsync() => (await NewPatientWithEmailAsync()).Client;

    public async Task<(HttpClient Client, string Email)> NewPatientWithEmailAsync()
    {
        var email = $"patient-{Guid.NewGuid():N}@example.com";
        var client = Factory.CreateClient();
        var tokens = await client.SignInAsync(email);
        return (client.WithBearer(tokens.AccessToken), email);
    }

    public async Task<AvailabilityResponse> AvailabilityAsync(DateOnly? day = null) =>
        (await Factory.CreateClient().GetFromJsonAsync<AvailabilityResponse>(
            $"/api/availability?serviceId={Service.Id}&date={(day ?? Day):yyyy-MM-dd}", TestJson.Options, Ct))!;

    public async Task<List<DateTime>> FreeStartsAsync(DateOnly? day = null) =>
        [.. (await AvailabilityAsync(day)).Practitioners.Single(p => p.PractitionerId == Practitioner.Id).Slots.Select(s => s.StartUtc)];

    public static Task<HttpResponseMessage> RescheduleAsync(HttpClient client, Guid bookingId, DateTime startUtc) =>
        client.PostAsJsonAsync($"/api/bookings/{bookingId}/reschedule", new RescheduleBookingRequest(startUtc), TestJson.Options, Ct);

    public static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid bookingId, string? reason = null) =>
        client.PostAsJsonAsync($"/api/bookings/{bookingId}/cancel", new CancelBookingRequest(reason), TestJson.Options, Ct);

    public Task<HttpResponseMessage> BookAsync(HttpClient patient, DateTime startUtc, string? notes = null) =>
        patient.PostAsJsonAsync("/api/bookings", new CreateBookingRequest(Service.Id, Practitioner.Id, startUtc, notes), TestJson.Options, Ct);
}
