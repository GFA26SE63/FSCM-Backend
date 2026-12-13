using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FSCM.Application.Features.Picking;
using FSCM.Persistence.WarehouseWork;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace FSCM.IntegrationTests.Api;

public sealed class CartonOnlyWarehouseApiTests
{
    [Fact]
    public void Pallet_management_and_bulk_picking_have_no_registered_public_routes()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        var actions = factory.Services.GetRequiredService<IActionDescriptorCollectionProvider>()
            .ActionDescriptors.Items.OfType<ControllerActionDescriptor>();
        var obsolete = actions.Where(action => action.ControllerName == "WarehousePallets" ||
            action.ControllerName == "WarehouseDocuments" && action.ActionName is "PickingPallet" or "PickPallet" or "PreviewPallet" or "ScanPallet" or "MissingPallet" ||
            action.AttributeRouteInfo?.Template?.EndsWith("/receive-pallet", StringComparison.Ordinal) == true ||
            action.AttributeRouteInfo?.Template?.EndsWith("/factory-receipts/from-pallet", StringComparison.Ordinal) == true ||
            action.ControllerName == "Inventory" && action.ActionName == "PalletCount")
            .Select(action => action.AttributeRouteInfo!.Template).ToArray();
        Assert.Empty(obsolete);
    }

    [Theory]
    [InlineData("warehouse-pallets")]
    [InlineData("warehouse-pallets/move")]
    [InlineData("warehouse-documents/factory-receipts/from-pallet")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/pallet-scans")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/missing-pallet")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/receive-pallet")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/pick-pallet")]
    public async Task Retired_pallet_mutations_cannot_be_reached_even_by_admin(string route)
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.Admin));
        // Malformed DTO values distinguish a still-routable endpoint (400) from a removed route.
        var response = await client.PostAsJsonAsync("/api/v1/" + route,
            new { warehouseId = "invalid", operationId = "invalid", expectedVersion = "invalid" });
        if (route.EndsWith("/pallet-scans", StringComparison.Ordinal))
            Assert.Equal(HttpStatusCode.MethodNotAllowed, response.StatusCode); // Historical GET remains read-only.
        else
            Assert.Contains(response.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Gone });
    }
    [Theory]
    [InlineData("Admin")]
    [InlineData("WarehouseKeeper")]
    public async Task Retired_services_cannot_restore_pallet_selection_without_a_public_route(string role)
    {
        var service = new WarehouseWorkService(null!, null!, null!, null!, null!, TimeProvider.System, null!);
        var id = Guid.NewGuid();
        var actor = Guid.NewGuid();
        Func<Task>[] operations = [
            () => service.WarehousePalletsAsync(id, actor, role, default),
            () => service.WarehousePalletDetailAsync(id, "OLD-PALLET", actor, role, default),
            () => service.WarehousePalletByIdAsync(id, actor, role, default),
            () => service.CreateWarehousePalletAsync(new(Guid.NewGuid(), id), actor, role, default),
            () => service.MoveWarehousePalletAsync(new(Guid.NewGuid(), id, "OLD-PALLET", "OTHER", "snapshot", "snapshot", ["C1"], true), actor, role, default),
            () => service.PickingPalletAsync(id, "OLD-PALLET", actor, role, default),
            () => service.PickWarehousePalletAsync(id, new(Guid.NewGuid(), "OLD-PALLET", "snapshot", "Full", 50, [], 1), actor, role, default),
            () => service.PickWarehousePalletAsync(id, new(Guid.NewGuid(), "OLD-PALLET", "snapshot", "Negative", 40, ["retained-C1"], 1), actor, role, default)
        ];
        foreach (var operation in operations)
            Assert.Equal("not_found", (await Assert.ThrowsAsync<PickingOperationException>(operation)).Code);
    }

    [Theory]
    [InlineData("warehouse-pallets?warehouseId=invalid")]
    [InlineData("warehouse-pallets/detail?warehouseId=invalid&code=OLD-PALLET")]
    [InlineData("warehouse-pallets/00000000-0000-0000-0000-000000000001/qr")]
    [InlineData("warehouse-pallets/00000000-0000-0000-0000-000000000001/label")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/picking-pallet?code=OLD-PALLET")]
    [InlineData("inventory/pallet-count?warehouseId=invalid")]
    [InlineData("warehouse-documents/00000000-0000-0000-0000-000000000001/pallet-preview")]
    public async Task Pallet_listing_selection_and_label_routes_stay_removed_for_admin(string route)
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.Admin));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/api/v1/" + route)).StatusCode);
    }

    [Fact]
    public async Task Graphql_does_not_expose_warehouse_pallet_counts()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.Admin));
        var response = await client.PostAsJsonAsync("/graphql", new {
            query = "{ warehousePalletCount(warehouseId: \"00000000-0000-0000-0000-000000000001\") { warehouseId currentPalletCount } }"
        });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.TryGetProperty("errors", out _));
        Assert.Contains("warehousePalletCount", body.ToString());
    }

    [Fact]
    public async Task Carton_supplement_cannot_call_the_legacy_pallet_receiving_path_without_linkage()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.Admin));
        var response = await client.PostAsJsonAsync(
            "/api/v1/warehouse-documents/00000000-0000-0000-0000-000000000001/receive-carton-supplement",
            new { palletCode = "CDL-LEGACY-LINE", expectedVersion = 1, cartons = Array.Empty<object>() });
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("supplement", body.ToString(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Carton_supplement_keeps_the_existing_receiving_operation_and_screen_grants()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        const string path = "/api/v1/warehouse-documents/00000000-0000-0000-0000-000000000001/receive-carton-supplement";
        var malformed = new { expectedVersion = "invalid" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        factory.SetPermissions("WarehouseKeeper", "warehouse-inbound");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
        factory.SetPermissions("WarehouseKeeper", "warehouse-inbound", "api:WarehouseDocuments.ReceivePallet");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, malformed)).StatusCode);
    }

    [Fact]
    public async Task Factory_source_line_receipt_requires_a_line_and_keeps_its_existing_operation_grant()
    {
        using var factory = new IdentityAuthorizationTests.IdentityApiFactory();
        using var client = factory.CreateClient();
        const string path = "/api/v1/warehouse-documents/factory-receipts/from-line";
        var blankLine = new { lineCode = " " };
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsJsonAsync(path, blankLine)).StatusCode);
        client.DefaultRequestHeaders.Authorization = new("Bearer", factory.CreateToken(factory.WarehouseKeeper));
        factory.SetPermissions("WarehouseKeeper", "warehouse-inbound");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync(path, blankLine)).StatusCode);
        factory.SetPermissions("WarehouseKeeper", "warehouse-inbound", "api:WarehouseDocuments.PrepareFactory");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, blankLine)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path, new { palletCode = "OLD-PALLET" })).StatusCode);
    }

}
