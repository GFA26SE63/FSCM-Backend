using System.Text.Json;
using FSCM.Application.Features.DeliveryWaves;
using FSCM.Application.Features.WarehouseConfiguration;

namespace FSCM.UnitTests.Orders;

public sealed class DeliveryPreparationTests
{
    [Fact]
    public void Window_uses_Vietnam_midnight_and_includes_lead_time()
    {
        var settings = new DeliveryPreparationSettings();
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.FromHours(7)),
            settings.OpensAt(new DateOnly(2026, 12, 15)));
        Assert.Equal(new DateTimeOffset(2026, 12, 14, 14, 0, 0, TimeSpan.FromHours(7)),
            settings.OpensAt(new DateOnly(2026, 12, 15), new(2026, 12, 15, 14, 0, 0, TimeSpan.FromHours(7))));
        Assert.Null(settings.OpensAt(null));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"enabled\":true,\"leadHours\":\"24\",\"retryMinutes\":15}")]
    [InlineData("{\"enabled\":true,\"leadHours\":169,\"retryMinutes\":15}")]
    [InlineData("{\"enabled\":true,\"leadHours\":-1,\"retryMinutes\":15}")]
    [InlineData("{\"enabled\":true,\"leadHours\":24,\"retryMinutes\":0}")]
    [InlineData("{\"enabled\":true,\"leadHours\":24.5,\"retryMinutes\":15}")]
    public void Invalid_configuration_is_rejected(string json)
    {
        using var value = JsonDocument.Parse(json);
        Assert.Throws<WarehouseConfigurationOperationException>(() => DeliveryPreparationSettings.Parse(value.RootElement));
    }

    [Fact]
    public void Configuration_can_disable_automation_without_disabling_manual_preparation()
    {
        using var json = JsonDocument.Parse("{\"enabled\":false,\"leadHours\":0,\"retryMinutes\":60}");
        Assert.Equal(new(false, 0, 60), DeliveryPreparationSettings.Parse(json.RootElement));
        Assert.False(DeliveryPreparationSettings.Retryable("Quoted"));
        Assert.False(DeliveryPreparationSettings.Retryable("PaymentPending"));
        Assert.True(DeliveryPreparationSettings.Retryable("OutOfStock"));
    }

    [Theory]
    [InlineData("Admin")]
    [InlineData("Operator")]
    public void Staff_can_access_both_bulk_preparation_operations(string role)
    {
        Assert.Contains("api:DeliveryPlans.PrepareReady", FSCM.Domain.Authorization.SystemRoleGrants.For(role));
        Assert.Contains("api:DeliveryPlanning.PrepareReady", FSCM.Domain.Authorization.SystemRoleGrants.For(role));
    }

    [Fact]
    public void Reconfirmation_blocks_preparation_even_if_status_is_confirmed()
    {
        Assert.Throws<FSCM.Application.Features.Orders.OrderOperationException>(() => DeliveryWaveRules.RequirePreparation(
            new() { Status = "Confirmed", RequiresReconfirmation = true },
            new() { WarehouseId = Guid.NewGuid(), DeliveryDate = new(2026, 12, 15) }));
    }
}
