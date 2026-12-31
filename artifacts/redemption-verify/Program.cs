using System.Text.Json;
using Npgsql;

using var config = JsonDocument.Parse(File.ReadAllText("src/FSCM.API/appsettings.json"),
    new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
await using var connection = new NpgsqlConnection(config.RootElement.GetProperty("ConnectionStrings").GetProperty("DefaultConnection").GetString());
await connection.OpenAsync();
await using var transaction = await connection.BeginTransactionAsync();
await using (var readOnly = new NpgsqlCommand("SET TRANSACTION READ ONLY", connection, transaction))
    await readOnly.ExecuteNonQueryAsync();
await using (var command = new NpgsqlCommand("""
    SELECT count(*) AS total,
        count(*) FILTER (WHERE "Code" IS NULL OR btrim("Code") = '') AS missing,
        count(*) FILTER (WHERE "Code" !~ '^DQ-[0-9]{8}-[0-9]{4,}$') AS invalid,
        count("Code") - count(DISTINCT "Code") AS duplicates
    FROM "REWARD_REDEMPTION";
    """, connection, transaction))
{
    await using var reader = await command.ExecuteReaderAsync();
    await reader.ReadAsync();
    Console.WriteLine($"Total={reader.GetInt64(0)}; Missing={reader.GetInt64(1)}; Invalid={reader.GetInt64(2)}; Duplicates={reader.GetInt64(3)}");
    if (reader.GetInt64(1) + reader.GetInt64(2) + reader.GetInt64(3) != 0) Environment.ExitCode = 1;
}
await using (var command = new NpgsqlCommand("""
    SELECT "Code" FROM "REWARD_REDEMPTION" ORDER BY "CreatedAt" DESC, "Id" DESC LIMIT 3;
    """, connection, transaction))
{
    await using var reader = await command.ExecuteReaderAsync();
    while (await reader.ReadAsync()) Console.WriteLine(reader.GetString(0));
}
await transaction.RollbackAsync();
