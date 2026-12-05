using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ClinicBook.Api.Features.Practitioners;
using ClinicBook.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Http;

namespace ClinicBook.IntegrationTests;

public sealed class ScheduleTests(MySqlFixture mySql) : IDisposable
{
    private readonly ClinicApiFactory _factory = new(mySql);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WorkingHoursRequest MondayAndTuesday() => new(
    [
        new WorkingHoursItem(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0)),
        new WorkingHoursItem(DayOfWeek.Monday, new TimeOnly(13, 0), new TimeOnly(17, 0)),
        new WorkingHoursItem(DayOfWeek.Tuesday, new TimeOnly(9, 0), new TimeOnly(12, 30)),
    ]);

    // ---------- working hours ----------

    [Fact]
    public async Task A_practitioner_sets_their_own_hours_and_anyone_can_read_them()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);

        var put = await self.PutAsJsonAsync($"/api/practitioners/{p.Id}/working-hours", MondayAndTuesday(), Ct);
        var raw = await _factory.CreateClient().GetStringAsync($"/api/practitioners/{p.Id}/working-hours", Ct);
        var hours = JsonSerializer.Deserialize<WorkingHoursResponse>(raw, TestJson.Options)!;

        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal("Asia/Manila", hours.TimeZone);
        Assert.Equal(3, hours.Intervals.Count);
        Assert.Contains("\"Monday\"", raw, StringComparison.Ordinal); // enums are readable strings
        Assert.Contains("\"09:00:00\"", raw, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Replacing_hours_removes_the_old_schedule()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);
        await self.PutAsJsonAsync($"/api/practitioners/{p.Id}/working-hours", MondayAndTuesday(), Ct);

        var friday = new WorkingHoursRequest([new WorkingHoursItem(DayOfWeek.Friday, new TimeOnly(10, 0), new TimeOnly(14, 0))]);
        await admin.PutAsJsonAsync($"/api/practitioners/{p.Id}/working-hours", friday, Ct);
        var hours = await _factory.CreateClient().GetFromJsonAsync<WorkingHoursResponse>(
            $"/api/practitioners/{p.Id}/working-hours", TestJson.Options, Ct);

        Assert.Equal(DayOfWeek.Friday, Assert.Single(hours!.Intervals).DayOfWeek);
    }

    [Fact]
    public async Task Overlapping_hours_return_a_validation_problem_listing_the_clash()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);

        var response = await self.PutAsJsonAsync($"/api/practitioners/{p.Id}/working-hours", new WorkingHoursRequest(
        [
            new WorkingHoursItem(DayOfWeek.Monday, new TimeOnly(9, 0), new TimeOnly(12, 0)),
            new WorkingHoursItem(DayOfWeek.Monday, new TimeOnly(11, 0), new TimeOnly(13, 0)),
        ]), Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<HttpValidationProblemDetails>(Ct);
        Assert.Contains("overlaps", Assert.Single(problem!.Errors["workingHours"]), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Practitioners_cannot_edit_someone_elses_schedule_and_patients_cannot_edit_any()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (target, _) = await _factory.CreatePractitionerAsync(admin);
        var (_, colleague) = await _factory.CreatePractitionerAsync(admin);
        var patientTokens = await _factory.CreateClient().SignInAsync($"p-{Guid.NewGuid():N}@example.com");
        var patient = _factory.CreateClient().WithBearer(patientTokens.AccessToken);

        var byColleague = await colleague.PutAsJsonAsync($"/api/practitioners/{target.Id}/working-hours", MondayAndTuesday(), Ct);
        var byPatient = await patient.PutAsJsonAsync($"/api/practitioners/{target.Id}/working-hours", MondayAndTuesday(), Ct);
        var byAdmin = await admin.PutAsJsonAsync($"/api/practitioners/{target.Id}/working-hours", MondayAndTuesday(), Ct);

        Assert.Equal(HttpStatusCode.Forbidden, byColleague.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, byPatient.StatusCode);
        Assert.Equal(HttpStatusCode.OK, byAdmin.StatusCode);
    }

    // ---------- time off ----------

    [Fact]
    public async Task Time_off_in_clinic_local_time_is_stored_as_utc()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);

        var response = await self.PostAsJsonAsync($"/api/practitioners/{p.Id}/time-off", new TimeOffRequest(
            new DateTime(2027, 3, 1, 9, 0, 0), new DateTime(2027, 3, 3, 0, 0, 0), "Conference"), Ct);
        var created = await response.Content.ReadFromJsonAsync<TimeOffResponse>(Ct);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(new DateTime(2027, 3, 1, 1, 0, 0, DateTimeKind.Utc), created!.StartUtc); // Manila is UTC+8
        Assert.Equal(new DateTime(2027, 3, 1, 9, 0, 0), created.StartLocal);
        Assert.Equal("Conference", created.Reason);
    }

    [Fact]
    public async Task Time_off_sent_with_a_utc_offset_is_rejected_to_avoid_ambiguity()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);

        var response = await self.PostAsJsonAsync($"/api/practitioners/{p.Id}/time-off", new
        {
            startLocal = "2027-03-01T09:00:00Z",
            endLocal = "2027-03-01T12:00:00Z",
        }, Ct);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Overlapping_time_off_is_rejected_but_adjacent_time_off_is_allowed()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);
        var url = $"/api/practitioners/{p.Id}/time-off";
        await self.PostAsJsonAsync(url, new TimeOffRequest(new DateTime(2027, 4, 1), new DateTime(2027, 4, 3), "Leave"), Ct);

        var overlapping = await self.PostAsJsonAsync(url,
            new TimeOffRequest(new DateTime(2027, 4, 2), new DateTime(2027, 4, 5), null), Ct);
        var adjacent = await self.PostAsJsonAsync(url,
            new TimeOffRequest(new DateTime(2027, 4, 3), new DateTime(2027, 4, 4), null), Ct);

        Assert.Equal(HttpStatusCode.Conflict, overlapping.StatusCode);
        Assert.Equal(HttpStatusCode.Created, adjacent.StatusCode);
    }

    [Fact]
    public async Task Time_off_can_be_listed_by_date_range_and_deleted()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (p, self) = await _factory.CreatePractitionerAsync(admin);
        var url = $"/api/practitioners/{p.Id}/time-off";
        var may = await (await self.PostAsJsonAsync(url,
            new TimeOffRequest(new DateTime(2027, 5, 10), new DateTime(2027, 5, 11), "Holiday"), Ct))
            .Content.ReadFromJsonAsync<TimeOffResponse>(Ct);
        await self.PostAsJsonAsync(url, new TimeOffRequest(new DateTime(2027, 8, 1), new DateTime(2027, 8, 2), "Leave"), Ct);

        var inMay = await self.GetFromJsonAsync<List<TimeOffResponse>>($"{url}?from=2027-05-01&to=2027-05-31", Ct);
        var delete = await self.DeleteAsync($"{url}/{may!.Id}", Ct);
        var deleteAgain = await self.DeleteAsync($"{url}/{may.Id}", Ct);
        var afterDelete = await self.GetFromJsonAsync<List<TimeOffResponse>>($"{url}?from=2027-05-01&to=2027-05-31", Ct);

        Assert.Equal(may.Id, Assert.Single(inMay!).Id);
        Assert.Equal(HttpStatusCode.NoContent, delete.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, deleteAgain.StatusCode);
        Assert.Empty(afterDelete!);
    }

    [Fact]
    public async Task Another_practitioners_time_off_is_private()
    {
        var admin = await _factory.CreateAdminClientAsync();
        var (target, _) = await _factory.CreatePractitionerAsync(admin);
        var (_, colleague) = await _factory.CreatePractitionerAsync(admin);

        var list = await colleague.GetAsync($"/api/practitioners/{target.Id}/time-off", Ct);
        var add = await colleague.PostAsJsonAsync($"/api/practitioners/{target.Id}/time-off",
            new TimeOffRequest(new DateTime(2027, 6, 1), new DateTime(2027, 6, 2), null), Ct);
        var anonymous = await _factory.CreateClient().GetAsync($"/api/practitioners/{target.Id}/time-off", Ct);

        Assert.Equal(HttpStatusCode.Forbidden, list.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, add.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    public void Dispose() => _factory.Dispose();
}
