using System.Reflection;
using FSCM.Persistence.DbContexts;
using FSCM.Persistence.WarehouseWork;
using Microsoft.EntityFrameworkCore;

await using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>()
    .UseNpgsql(AppDatabaseConfiguration.ReadConnectionString()).Options);
await using var transaction = await db.Database.BeginTransactionAsync();
await db.Database.ExecuteSqlRawAsync("SET TRANSACTION READ ONLY");
var warehouseIds = await db.WarehouseRecords.OrderBy(row => row.Code).Select(row => row.Id).Take(2).ToArrayAsync();
var productIds = await db.ProductRecords.OrderBy(row => row.Sku).Select(row => row.Id).Take(3).ToArrayAsync();
var service = new ReplenishmentService(db, TimeProvider.System, null!);
var method = typeof(ReplenishmentService).GetMethod("IssuableStockAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
var rows = await (Task<Dictionary<(Guid, Guid), decimal>>)method.Invoke(service, [warehouseIds, productIds, CancellationToken.None])!;
if (rows.Values.Any(quantity => quantity < 0)) throw new Exception("Negative issuable stock");
Console.WriteLine($"Read-only PostgreSQL query passed: {rows.Count} warehouse/SKU groups, all quantities non-negative.");
await transaction.RollbackAsync();
