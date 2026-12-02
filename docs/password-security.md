# Password failure policy and email notifications

Admin configures this under **Cấu hình hệ thống → Email & Xác thực → Sai mật khẩu & Khóa tài khoản**.

The existing `businessConfigurations { key value }` GraphQL read exposes these entries. Existing authorized `PUT /api/v1/configurations/batch` and `PUT /api/v1/configurations/{key}` commands publish versioned changes with the existing audit and concurrency safeguards. Account identity remains the user GUID; email and phone login use the same credential and counter. Mobile consumes the existing authentication error codes without a new client rule.

`auth.password_security` has exactly four fields:

```json
{
  "maxFailedAttempts": 5,
  "lockoutMinutes": 15,
  "notifyFailedPassword": true,
  "notifyAccountLocked": true
}
```

- `maxFailedAttempts`: integer 1–20. `lockoutMinutes`: integer 1–1440. The two notification fields must be booleans. Missing, unknown, duplicate or wrongly typed fields are rejected.
- Defaults apply until Admin saves an override; defaults are projected by the backend without inserting seed records. Each failed password reads the current policy. Already active lockouts retain their original expiry; the next failure uses the new policy.
- Password login and current-password verification share the counter and policy. A successful login clears the counter. At the threshold, the counter resets and the lockout expiry is saved before email delivery. At expiry, a new failure starts a new cycle.
- Before the threshold, send the failed-password email if enabled. At the threshold, send only the locked-account email if enabled. Requests while already locked send no additional email and do not extend the expiry. Unknown/inactive accounts do not send these notifications. Existing `invalid_credentials`, current-password validation and `account_locked` responses remain compatible.

Templates use the existing plain-text editor, validation and HTML escaping:

| Key | Allowed placeholders | Required in body |
| --- | --- | --- |
| `email.failed_password` | `recipientName`, `occurredAt`, `failedAttempts`, `maxFailedAttempts`, `remainingAttempts`, `lockoutMinutes` | `{{failedAttempts}}` |
| `email.account_locked` | The above plus `lockedUntil` | `{{lockedUntil}}` |

Timestamps in emails use UTC+07:00. These messages contain no password, token or OTP and do not include the OTP policy footer. The existing Brevo sender configuration is reused; there are no new secrets or environment settings. Provider errors are logged after the credential change commits and do not undo the lockout. Delivery follows the existing direct-send email mechanism; there is no durable retry queue.

No database schema change or new migration is required. Review pending migrations and run `dotnet ef database update --context AppDbContext --project src/FSCM.Persistence --startup-project src/FSCM.API` against the authoritative ignored API appsettings. Do not insert configuration defaults or business/demo accounts through seeders.
