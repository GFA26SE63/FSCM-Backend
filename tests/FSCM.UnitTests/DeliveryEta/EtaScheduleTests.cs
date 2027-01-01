using FSCM.Application.Features.DeliveryEta;
namespace FSCM.UnitTests.DeliveryEta;

[Trait("ProductionMethod", "DeliveryEtaService.GetScheduleAsync(DateOnly? businessDate, CancellationToken cancellationToken)")]
public sealed class EtaScheduleTests
{
    [Fact, Trait("CaseId", "ETA-SCHEDULE-01"), Trait("Classification", "N")]
    public async Task Explicit_business_date_resolves_dispatch_slots_in_sorted_order()
    { using var f = new EtaCaseFixture(); f.Schedule(await f.Service.GetScheduleAsync(new(2027, 1, 20), f.Token), new(2027, 1, 20)); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-02"), Trait("Classification", "N")]
    public async Task Missing_date_uses_the_configured_zone_across_UTC_month_rollover()
    { using var f = new EtaCaseFixture(); f.Schedule(await f.Service.GetScheduleAsync(null, f.Token)); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-03"), Trait("Classification", "N")]
    public async Task Pascal_case_configuration_is_also_bound()
    {
        using var f = new EtaCaseFixture(); f.Store.Config!.ConfigValue = "{\"TimeZone\":\"Asia/Ho_Chi_Minh\",\"PreparationMinutes\":240,\"BufferMinutes\":60,\"DispatchSlotsLocalTime\":[\"12:00\",\"06:00\"]}";
        f.Schedule(await f.Service.GetScheduleAsync(null, f.Token));
    }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-04"), Trait("Classification", "A")]
    public async Task Missing_published_configuration_is_reported()
    { using var f = new EtaCaseFixture(); f.Store.Config = null; await f.InvalidSchedule("not_found", "Business configuration 'eta.schedule' has not been published yet."); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-05"), Trait("Classification", "A")]
    public async Task Saved_array_instead_of_a_schedule_document_is_wrapped_as_a_validation_error()
    { using var f = new EtaCaseFixture(); f.Store.Config!.ConfigValue = "[]"; await f.InvalidSchedule("validation_error", "Business configuration 'eta.schedule' is not valid JSON:", true); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-06"), Trait("Classification", "A")]
    public async Task JSON_null_is_not_a_schedule()
    { using var f = new EtaCaseFixture(); f.Store.Config!.ConfigValue = "null"; await f.InvalidSchedule("validation_error", "Business configuration 'eta.schedule' is empty."); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-07"), Trait("Classification", "A")]
    public async Task Unavailable_time_zone_is_reported_as_validation()
    { using var f = new EtaCaseFixture(); f.Configure(zone: "FSCM/Unavailable"); await f.InvalidSchedule("validation_error", "Time zone 'FSCM/Unavailable' is not available on this host."); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-08"), Trait("Classification", "B")]
    public async Task Zero_preparation_and_buffer_are_accepted()
    { using var f = new EtaCaseFixture(); f.Configure(preparation: 0, buffer: 0); f.Schedule(await f.Service.GetScheduleAsync(null, f.Token), preparation: 0, buffer: 0); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-09"), Trait("Classification", "B")]
    public async Task Empty_dispatch_slot_collection_is_rejected()
    { using var f = new EtaCaseFixture(); f.Configure(slots: []); await f.InvalidSchedule("validation_error", "The ETA schedule needs at least one dispatch slot."); }
    [Fact, Trait("CaseId", "ETA-SCHEDULE-10"), Trait("Classification", "B")]
    public async Task Preparation_one_minute_below_zero_is_rejected()
    { using var f = new EtaCaseFixture(); f.Configure(preparation: -1); await f.InvalidSchedule("validation_error", "Preparation and buffer minutes cannot be negative."); }
}
