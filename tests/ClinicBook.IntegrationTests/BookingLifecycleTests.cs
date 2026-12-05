using System.Net;
using System.Net.Http.Json;
using ClinicBook.Api.Features.Bookings;
using ClinicBook.Domain.Bookings;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace ClinicBook.IntegrationTests;

/// <summary>Reschedule, cancellation window, complete / no-show, audit trail and the email outbox.</summary>
public sealed class BookingLifecycleTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<BookingResponse> ReadBooking(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return (await response.Content.ReadFromJsonAsync<BookingResponse>(TestJson.Options, Ct))!;
    }

    private static async Task<List<BookingHistoryEntry>> History(HttpClient client, Guid bookingId) =>
        (await client.GetFromJsonAsync<List<BookingHistoryEntry>>($"/api/bookings/{bookingId}/history", TestJson.Options, Ct))!;

    // ---------- reschedule ----------

    [Fact]
    public async Task Rescheduling_moves_the_booking_and_releases_the_old_time()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));

        var moved = await ReadBooking(await BookingScenario.RescheduleAsync(patient, booking.Id, clinic.Utc(10, 30)));
        var free = await clinic.FreeStartsAsync();

        Assert.Equal(clinic.Utc(10, 30), moved.StartUtc);
        Assert.Equal(clinic.Utc(11), moved.EndUtc);
        Assert.Contains(clinic.Utc(9), free);
        Assert.DoesNotContain(clinic.Utc(10, 30), free);
    }

    [Fact]
    public async Task A_booking_can_move_by_fifteen_minutes_into_its_own_time()
    {
        // 09:00–09:30 → 09:15–09:45 overlaps the booking's own time,
        // so the pre-check must not count that time as taken.
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));

        var moved = await ReadBooking(await BookingScenario.RescheduleAsync(patient, booking.Id, clinic.Utc(9, 15)));
        var slots = await _factory.QueryDbAsync(db => db.Set<BookingSlot>()
            .Where(s => s.BookingId == booking.Id).Select(s => s.SlotStartUtc).OrderBy(s => s).ToListAsync(Ct));

        Assert.Equal(clinic.Utc(9, 15), moved.StartUtc);
        Assert.Equal([clinic.Utc(9, 15), clinic.Utc(9, 30)], slots);
    }

    [Fact]
    public async Task Rescheduling_onto_another_booking_returns_409_and_changes_nothing()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var first = await clinic.NewPatientAsync();
        var second = await clinic.NewPatientAsync();
        var mine = await ReadBooking(await clinic.BookAsync(first, clinic.Utc(9)));
        await ReadBooking(await clinic.BookAsync(second, clinic.Utc(10)));

        var response = await BookingScenario.RescheduleAsync(first, mine.Id, clinic.Utc(9, 45)); // overlaps 10:00
        var after = await first.GetFromJsonAsync<BookingResponse>($"/api/bookings/{mine.Id}", TestJson.Options, Ct);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal(clinic.Utc(9), after!.StartUtc);
    }

    [Fact]
    public async Task A_reschedule_racing_new_bookings_for_the_same_time_cannot_double_book()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var mover = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(mover, clinic.Utc(9)));
        var others = await Task.WhenAll(Enumerable.Range(0, 9).Select(_ => clinic.NewPatientAsync()));

        var responses = await Task.WhenAll(
            others.Select(p => clinic.BookAsync(p, clinic.Utc(11)))
                .Append(BookingScenario.RescheduleAsync(mover, booking.Id, clinic.Utc(11))));

        Assert.Single(responses, r => r.IsSuccessStatusCode);
        Assert.All(responses.Where(r => !r.IsSuccessStatusCode), r => Assert.Equal(HttpStatusCode.Conflict, r.StatusCode));
        var activeAtEleven = await _factory.QueryDbAsync(db => db.Bookings.CountAsync(
            b => b.Status == BookingStatus.Confirmed && b.StartUtc == clinic.Utc(11), Ct));
        Assert.Equal(1, activeAtEleven);
    }

    // ---------- cancellation window ----------

    [Fact]
    public async Task Inside_the_cancellation_window_patients_are_refused_but_the_practitioner_can_cancel()
    {
        // A 96-hour window puts the scenario's bookings (three days ahead) inside it.
        using var factory = new ClinicApiFactory(mySql, new Dictionary<string, string?> { ["Booking:CancellationWindowHours"] = "96" });
        var clinic = await BookingScenario.CreateAsync(factory);
        var patient = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));

        var byPatient = await BookingScenario.CancelAsync(patient, booking.Id);
        var moveByPatient = await BookingScenario.RescheduleAsync(patient, booking.Id, clinic.Utc(10));
        var byPractitioner = await BookingScenario.CancelAsync(clinic.PractitionerClient, booking.Id, "Practitioner unwell");

        Assert.Equal(HttpStatusCode.BadRequest, byPatient.StatusCode);
        Assert.Contains("contact the clinic", await byPatient.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.BadRequest, moveByPatient.StatusCode);
        Assert.Equal(BookingStatus.Cancelled, (await ReadBooking(byPractitioner)).Status);
    }

    [Fact]
    public async Task Ten_simultaneous_cancels_succeed_exactly_once()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));

        var responses = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => BookingScenario.CancelAsync(patient, booking.Id)));

        // Losers either lost the optimistic-concurrency check (409) or saw it already cancelled (400).
        Assert.Single(responses, r => r.StatusCode == HttpStatusCode.OK);
        Assert.All(responses.Where(r => r.StatusCode != HttpStatusCode.OK),
            r => Assert.Contains(r.StatusCode, new[] { HttpStatusCode.Conflict, HttpStatusCode.BadRequest }));
        Assert.Single(await History(patient, booking.Id), h => h.Action == BookingAction.Cancelled);
    }

    // ---------- complete / no-show ----------

    [Fact]
    public async Task Practitioners_close_their_own_bookings_only_after_the_start()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var (_, otherPractitioner) = await _factory.CreatePractitionerAsync(clinic.Admin, clinic.Service.Id);
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));
        var complete = $"/api/bookings/{booking.Id}/complete";

        var tooEarly = await clinic.PractitionerClient.PostAsync(complete, null, Ct);
        _factory.Time.SetUtcNow(clinic.Utc(9, 10));
        var byPatient = await patient.PostAsync(complete, null, Ct);
        var byOtherPractitioner = await otherPractitioner.PostAsync(complete, null, Ct);
        var completed = await clinic.PractitionerClient.PostAsync(complete, null, Ct);
        var noShowAfterwards = await clinic.PractitionerClient.PostAsync($"/api/bookings/{booking.Id}/no-show", null, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, tooEarly.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byPatient.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, byOtherPractitioner.StatusCode);
        Assert.Equal(BookingStatus.Completed, (await ReadBooking(completed)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, noShowAfterwards.StatusCode);
    }

    [Fact]
    public async Task An_admin_can_mark_a_no_show()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));
        _factory.Time.SetUtcNow(clinic.Utc(9, 20));

        var noShow = await ReadBooking(await clinic.Admin.PostAsync($"/api/bookings/{booking.Id}/no-show", null, Ct));

        Assert.Equal(BookingStatus.NoShow, noShow.Status);
    }

    // ---------- audit trail ----------

    [Fact]
    public async Task Every_change_is_in_the_history_with_who_made_it()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var patient = await clinic.NewPatientAsync();
        var stranger = await clinic.NewPatientAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));
        await ReadBooking(await BookingScenario.RescheduleAsync(patient, booking.Id, clinic.Utc(10)));
        await ReadBooking(await BookingScenario.CancelAsync(clinic.PractitionerClient, booking.Id, "Clinic closed"));

        var history = await History(patient, booking.Id);
        var forStranger = await stranger.GetAsync($"/api/bookings/{booking.Id}/history", Ct);

        Assert.Equal([BookingAction.Created, BookingAction.Rescheduled, BookingAction.Cancelled], history.Select(h => h.Action));
        Assert.Equal(booking.PatientId, history[0].ActorUserId);
        Assert.Equal(booking.PatientName, history[1].ActorName);
        Assert.Equal(clinic.Utc(9), history[1].PreviousStartUtc);
        Assert.Equal(clinic.Utc(10), history[1].StartUtc);
        Assert.Equal("Dr. Test", history[2].ActorName);
        Assert.Equal("Clinic closed", history[2].Reason);
        Assert.Equal(HttpStatusCode.NotFound, forStranger.StatusCode);
    }

    // ---------- email outbox ----------

    [Fact]
    public async Task Booking_changes_send_one_email_each_to_the_patient()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        var (patient, email) = await clinic.NewPatientWithEmailAsync();
        var booking = await ReadBooking(await clinic.BookAsync(patient, clinic.Utc(9)));
        await ReadBooking(await BookingScenario.RescheduleAsync(patient, booking.Id, clinic.Utc(10)));
        await ReadBooking(await BookingScenario.CancelAsync(patient, booking.Id));

        Assert.Empty(_factory.Emails.Sent); // nothing is sent inside the request
        Assert.Equal(3, await _factory.ProcessOutboxAsync());
        Assert.Equal(0, await _factory.ProcessOutboxAsync()); // and nothing twice

        var sent = _factory.Emails.Sent.ToList();
        Assert.All(sent, m => Assert.Equal(email, m.To));
        Assert.StartsWith("Booking confirmed", sent[0].Subject, StringComparison.Ordinal);
        Assert.StartsWith("Booking moved", sent[1].Subject, StringComparison.Ordinal);
        Assert.Contains("09:00", sent[1].Body, StringComparison.Ordinal); // from …
        Assert.Contains("10:00", sent[1].Body, StringComparison.Ordinal); // … to, in clinic local time
        Assert.StartsWith("Booking cancelled", sent[2].Subject, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_rejected_booking_leaves_no_audit_entry_and_no_email()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        await ReadBooking(await clinic.BookAsync(await clinic.NewPatientAsync(), clinic.Utc(9)));
        var patients = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => clinic.NewPatientAsync()));

        // Race so that some requests pass the pre-check and are rejected by the database key.
        await Task.WhenAll(patients.Select(p => clinic.BookAsync(p, clinic.Utc(10))));

        var (audit, outbox) = await _factory.QueryDbAsync(async db =>
            (await db.AuditEntries.CountAsync(Ct), await db.OutboxMessages.CountAsync(Ct)));
        Assert.Equal(2, audit);
        Assert.Equal(2, outbox);
    }

    [Fact]
    public async Task A_failed_send_is_retried_with_backoff_and_eventually_given_up()
    {
        using var factory = new ClinicApiFactory(mySql, new Dictionary<string, string?>
        {
            ["Notifications:MaxAttempts"] = "3",
            ["Notifications:RetryBaseDelaySeconds"] = "30",
        });
        var clinic = await BookingScenario.CreateAsync(factory);
        await ReadBooking(await clinic.BookAsync(await clinic.NewPatientAsync(), clinic.Utc(9)));
        factory.Emails.FailNext(int.MaxValue);

        Assert.Equal(1, await factory.ProcessOutboxAsync()); // attempt 1 fails
        Assert.Equal(0, await factory.ProcessOutboxAsync()); // not due yet
        factory.Time.Advance(TimeSpan.FromSeconds(30));
        Assert.Equal(1, await factory.ProcessOutboxAsync()); // attempt 2 fails, next in 60 s
        factory.Time.Advance(TimeSpan.FromSeconds(59));
        Assert.Equal(0, await factory.ProcessOutboxAsync());
        factory.Time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, await factory.ProcessOutboxAsync()); // attempt 3 fails → give up
        factory.Time.Advance(TimeSpan.FromHours(2));
        Assert.Equal(0, await factory.ProcessOutboxAsync());

        var message = await factory.QueryDbAsync(db => db.OutboxMessages.SingleAsync(Ct));
        Assert.Equal(3, message.Attempts);
        Assert.NotNull(message.FailedUtc);
        Assert.Null(message.SentUtc);
        Assert.Contains("Simulated mail provider outage", message.LastError, StringComparison.Ordinal);
        Assert.Empty(factory.Emails.Sent);
    }

    [Fact]
    public async Task A_send_that_fails_once_succeeds_on_retry()
    {
        var clinic = await BookingScenario.CreateAsync(_factory);
        await ReadBooking(await clinic.BookAsync(await clinic.NewPatientAsync(), clinic.Utc(9)));
        _factory.Emails.FailNext(1);

        await _factory.ProcessOutboxAsync();
        _factory.Time.Advance(TimeSpan.FromSeconds(30));
        await _factory.ProcessOutboxAsync();

        Assert.Single(_factory.Emails.Sent);
        var message = await _factory.QueryDbAsync(db => db.OutboxMessages.SingleAsync(Ct));
        Assert.Equal(2, message.Attempts);
        Assert.NotNull(message.SentUtc);
    }

    public void Dispose() => _factory.Dispose();
}
