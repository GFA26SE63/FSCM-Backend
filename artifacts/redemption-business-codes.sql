START TRANSACTION;
ALTER TABLE "REWARD_REDEMPTION" ADD "Code" character varying(40);

WITH numbered AS (
    SELECT "Id", ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date AS day,
        row_number() OVER (
            PARTITION BY ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
            ORDER BY "CreatedAt", "Id") AS number
    FROM "REWARD_REDEMPTION"
)
UPDATE "REWARD_REDEMPTION" AS target
SET "Code" = 'DQ-' || to_char(numbered.day, 'YYYYMMDD') || '-' ||
    lpad(numbered.number::text, greatest(4, length(numbered.number::text)), '0')
FROM numbered WHERE target."Id" = numbered."Id";

INSERT INTO "BUSINESS_DOCUMENT_SEQUENCE" ("DocumentType", "BusinessDate", "LastNumber")
SELECT 'DQ', ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date, count(*)::integer
FROM "REWARD_REDEMPTION"
GROUP BY ("CreatedAt" AT TIME ZONE 'Asia/Ho_Chi_Minh')::date
ON CONFLICT ("DocumentType", "BusinessDate") DO UPDATE
SET "LastNumber" = greatest("BUSINESS_DOCUMENT_SEQUENCE"."LastNumber", EXCLUDED."LastNumber");

CREATE UNIQUE INDEX "IX_REWARD_REDEMPTION_Code" ON "REWARD_REDEMPTION" ("Code");

INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
VALUES ('20261230164237_AddRedemptionBusinessCodes', '10.0.10');

COMMIT;

