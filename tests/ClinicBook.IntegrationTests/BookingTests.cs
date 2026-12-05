using System.Net;
using System.Net.Http.Json;
using ClinicBook.Api.Features.Bookings;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.Api.Infrastructure;
using ClinicBook.Domain.Bookings;
using ClinicBook.IntegrationTests.Infrastructure;

namespace ClinicBook.IntegrationTests;

public sealed class BookingTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<BookingResponse> ReadBooking(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync<BookingResponse>(TestJson.Options, Ct))!;

    // ---------- availability ----------

    [Fact]
    public async Task Availability_lists_every_fifteen_minutes_in_local_and_utc_time()
    {
        var clinic = await BookingScenario.CreateAsync(_factory, durationMinutes: 30);

        var availability = await clinic.AvailabilityAsync();
        var slots = availability.Practitioners.Single().Slots;

        Assert.Equal("Asia/Manila", availability.TimeZone);
        Assert.Equal(11, slots.Count); // 09:00 … 11:30, each ending by 12:00
        Assert.Equal(new TimeOnly(9, 0), TimeOnly.FromDateTime(slots[0].StartLocal));
        Assert.Equal(clinic.Utc(9), slots[0].StartUtc);
        Assert.Equal(new TimeOnly(12, 0), TimeOnly.FromDateTime(slots[^1].EndLocal));
    }

    [Fact]
    public async Task Time_off_and_the_lead_time_remove_slots()
    {
        var clinic = await BookingScenario.CreateAsync(_factory, durationMinutes: 30);
        var day = clinic.Day;
        (await clinic.PractitionerClient.PostAsJsonAsync($"/api/practitioners/{clinic.Practitioner.Id}/time-off",
            new TimeOffRequest(day.ToDateTime(new TimeOnly(10, 30)), day.ToDateTime(new TimeOnly(12, 0)), "Seminar"), Ct))
            .EnsureSuccessStatusCode();

        // It is now 08:45 that day. With a 60-minute lead time the earliest start is 09:45,
        // and time off from 10:30 means a 30-minute slot must start by 10:00.
        _factory.Time.SetUtcNow(clinic.Utc(8, 45, day));
        var free = await clinic.FreeStartsAsync(day);

        Assert.Equal([clinic.Utc(9, 45, day), clinic.Utc(10, 0, day)], free);
    }

    [Fact]
    public async Task Nothing_is_offered_beyond_the_booking_horizon()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);

        var free = await clinic.FreeStartsAsync(clinic.Day.AddDays(70));

        Assert.Empty(free);
    }

    // ---------- booking ----------

    [Fact]
    public async Task A_patient_books_a_slot_and_overlapping_starts_disappear_from_availability()
    {
        var clinic = await BookingScenario.CreateAsync(_factory, durationMinutes: 45);
        var patient = await clinic.NewPatientAsync();

        var response = await clinic.BookAsync(patient, clinic.Utc(9), "First visit");
        var booking = await ReadBooking(response);
        var free = await clinic.FreeStartsAsync();

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(BookingStatus.Confirmed, booking.Status);
        Assert.Equal(clinic.Utc(9).AddMinutes(45), booking.EndUtc);
        Assert.Equal("Dr. Test", booking.PractitionerName);
        // 09:00–09:45 is taken, so starts at 09:00, 09:15 and 09:30 would overlap; 09:45 is free.
        Assert.DoesNotContain(clinic.Utc(9, 30), free);
        Assert.Equal(clinic.Utc(9, 45), free.Min());
    }

    [Fact]
    public async Task Booking_a_taken_or_out_of_hours_time_returns_409()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var first = await clinic.NewPatientAsync();
        var second = await clinic.NewPatientAsync();
        await clinic.BookAsync(first, clinic.Utc(10));

        var taken = await clinic.BookAsync(second, clinic.Utc(10));
        var afterHours = await clinic.BookAsync(second, clinic.Utc(13));
        var offGrid = await clinic.BookAsync(second, clinic.Utc(10, 5));

        Assert.Equal(HttpStatusCode.Conflict, taken.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, afterHours.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, offGrid.StatusCode);
    }

    [Fact]
    public async Task Start_times_without_a_utc_marker_are_rejected()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();

        var response = await patient.PostAsJsonAsync("/api/bookings", new
        {
            serviceId = clinic.Service.Id,
            practitionerId = clinic.Practitioner.Id,
            startUtc = clinic.Day.ToDateTime(new TimeOnly(9, 0)).ToString("yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
        }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Only_patients_can_book()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);

        var byAdmin = await clinic.BookAsync(clinic.Admin, clinic.Utc(9));
        var byPractitioner = await clinic.BookAsync(clinic.PractitionerClient, clinic.Utc(9));
        var anonymous = await clinic.BookAsync(_factory.CreateClient(), clinic.Utc(9));

        Assert.Equal(HttpStatusCode.Forbidden, byAdmin.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byPractitioner.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    // ---------- concurrency: the core guarantee ----------

    [Fact]
    public async Task Ten_patients_racing_for_the_same_slot_produce_exactly_one_booking()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patients = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => clinic.NewPatientAsync()));

        var responses = await Task.WhenAll(patients.Select(p => clinic.BookAsync(p, clinic.Utc(11))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        Assert.Equal(9, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        var all = await clinic.Admin.GetFromJsonAsync<PagedResponse<BookingResponse>>(
            $"/api/bookings?practitionerId={clinic.Practitioner.Id}&status=Confirmed", TestJson.Options, Ct);
        Assert.Equal(1, all!.TotalCount);
    }

    [Fact]
    public async Task Overlapping_bookings_with_different_start_times_cannot_both_win_a_race()
    {
        // 45-minute appointments at 09:00 (09:00–09:45) and 09:30 (09:30–10:15) share the 09:30 block.
        var clinic = await BookingScenario.CreateAsync(_factory, durationMinutes: 45);
        var patients = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => clinic.NewPatientAsync()));

        var responses = await Task.WhenAll(patients.Select((p, i) =>
            clinic.BookAsync(p, i % 2 == 0 ? clinic.Utc(9) : clinic.Utc(9, 30))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
    }

    // ---------- visibility and cancellation ----------

    [Fact]
    public async Task Bookings_are_visible_to_the_patient_their_practitioner_and_admins_only()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var owner = await clinic.NewPatientAsync();
        var stranger = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(owner, clinic.Utc(9)));

        var byOwner = await owner.GetAsync($"/api/bookings/{booking.Id}", Ct);
        var byStranger = await stranger.GetAsync($"/api/bookings/{booking.Id}", Ct);
        var practitionerList = await clinic.PractitionerClient.GetFromJsonAsync<PagedResponse<BookingResponse>>("/api/bookings", TestJson.Options, Ct);
        var strangerList = await stranger.GetFromJsonAsync<PagedResponse<BookingResponse>>("/api/bookings", TestJson.Options, Ct);

        Assert.Equal(HttpStatusCode.OK, byOwner.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode); // does not reveal that it exists
        Assert.Contains(practitionerList!.Items, b => b.Id == booking.Id);
        Assert.Empty(strangerList!.Items);
    }

    [Fact]
    public async Task Cancelling_frees_the_time_for_someone_else()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var first = await clinic.NewPatientAsync();
        var second = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(first, clinic.Utc(9)));

        var cancel = await first.PostAsJsonAsync($"/api/bookings/{booking.Id}/cancel", new CancelBookingRequest("Feeling better"), Ct);
        var cancelled = await ReadBooking(cancel);
        var rebook = await clinic.BookAsync(second, clinic.Utc(9));

        Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        Assert.Equal(BookingStatus.Cancelled, cancelled.Status);
        Assert.Equal("Feeling better", cancelled.CancellationReason);
        Assert.Equal(HttpStatusCode.Created, rebook.StatusCode);
    }

    [Fact]
    public async Task A_booking_cannot_be_cancelled_twice_or_by_another_patient()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var owner = await clinic.NewPatientAsync();
        var stranger = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(owner, clinic.Utc(9)));

        var byStranger = await stranger.PostAsJsonAsync($"/api/bookings/{booking.Id}/cancel", new CancelBookingRequest(null), Ct);
        await owner.PostAsJsonAsync($"/api/bookings/{booking.Id}/cancel", new CancelBookingRequest(null), Ct);
        var again = await owner.PostAsJsonAsync($"/api/bookings/{booking.Id}/cancel", new CancelBookingRequest(null), Ct);

        Assert.Equal(HttpStatusCode.NotFound, byStranger.StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
    }

    public void Dispose() => _factory.Dispose();
}
