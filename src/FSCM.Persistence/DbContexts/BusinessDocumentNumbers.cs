using System.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace FSCM.Persistence.DbContexts;

internal static class BusinessDocumentNumbers
{
    internal static async Task<int> NextAsync(AppDbContext db, string prefix, DateOnly businessDate, CancellationToken ct)
    {
        var connection = db.Database.GetDbConnection();
        var openedHere = connection.State != ConnectionState.Open;
        if (openedHere) await connection.OpenAsync(ct);
        try
        {
            await using var command = connection.CreateCommand();
            command.Transaction = db.Database.CurrentTransaction?.GetDbTransaction();
            command.CommandText = """
                INSERT INTO "BUSINESS_DOCUMENT_SEQUENCE" ("DocumentType", "BusinessDate", "LastNumber")
                VALUES (@docType, @businessDate, 1)
                ON CONFLICT ("DocumentType", "BusinessDate") DO UPDATE
                SET "LastNumber" = "BUSINESS_DOCUMENT_SEQUENCE"."LastNumber" + 1
                RETURNING "LastNumber";
                """;
            command.Parameters.Add(new NpgsqlParameter<string>("docType", prefix));
            command.Parameters.Add(new NpgsqlParameter<DateOnly>("businessDate", businessDate));
            return Convert.ToInt32(await command.ExecuteScalarAsync(ct));
        }
        finally
        {
            if (openedHere) await connection.CloseAsync();
        }
    }
}
