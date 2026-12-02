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

## Account activity and temporary login lockouts

These are independent states. `UserAccount.IsActive` controls account activation; `UserCredential.LockoutEndAt` controls temporary password lockout. Changing account activity does not clear the lockout or failed-attempt counter. Clearing a temporary lockout does not activate an inactive account, change its password, or revoke/issue tokens.

On **Người dùng**, use **Khóa đăng nhập → Đang tạm khóa do sai mật khẩu**. Activity and temporary-lock status are separate columns. Inactive accounts with a temporary lock remain in this list. The server filters before counting and pagination; expired locks are excluded. The filtered list refreshes every 15 seconds.

GraphQL contract (the optional filter can combine with `isActive`, role and search):

```graphql
query LockedUsers($page: Int!, $pageSize: Int!) {
  entities {
    userReads(temporarilyLocked: true, page: $page, pageSize: $pageSize) {
      totalCount page pageSize
      items { id fullName email phone isActive lockedUntil }
    }
  }
}
```

`POST /api/v1/users/{userId}/login-lockout/unlock` requires the distinct `api:Users.UnlockLogin` operation and its `users` screen mapping. Admin has access; delegated roles must have the explicit operation and mapped screen. Body:

```json
{"reason":"Đã xác minh yêu cầu hỗ trợ","expectedLockedUntil":"2026-12-02T10:15:00+07:00"}
```

The reason is required, trimmed and limited to 2000 characters. `expectedLockedUntil` is the exact timestamp returned by the read. Success returns 204 and clears only the lockout and counter, with a `LoginLockoutCleared` audit containing actor, time and reason. An already cleared/expired lock is a no-op, preserving new failures incurred after an earlier unlock. A different current lock returns 409; missing account returns 404; invalid payload returns 400; unauthorized access returns 401/403. Credential concurrency checks include lock expiry so a simultaneous password failure or another unlock cannot be overwritten silently. Inactive accounts remain unable to sign in after unlock.

Migration `20261202042003_SeparateAccountLoginLockout` records the EF concurrency metadata and adds the new operation's screen mappings using the existing account-status mappings. It does not alter tables/indexes/constraints, change user lockout data, or grant new permissions to existing delegated roles. It is forward-only. Review pending migrations and run `dotnet ef database update --context AppDbContext --project src/FSCM.Persistence --startup-project src/FSCM.API` against the authoritative ignored API appsettings. No seed operations are required.
