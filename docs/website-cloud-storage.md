# Cloud Storage and the Discord Relay for the Website (MobileGnollHackLogger)

GnollHack clients no longer hold a storage account key or a Discord webhook. The website hands out **short-lived SAS URLs for single blobs** for cloud save transfers and replays, and **relays Discord posts** with the webhook URLs kept in its own configuration. The code is in `MobileGnollHackLogger/Areas/API/`: `CloudController`, `CloudStorageService`, `CloudPathRules`, `ForumPostController` and `DiscordRelayService`.

---

## 1. Endpoints

All are `POST` with a `multipart/form-data` body and require `AntiForgeryToken` (401 `AntiForgeryToken is invalid.` otherwise). The token is an app identifier that turns away generic scanners, not a secret. Every refusal the controllers produce is plain text.

| Route | Auth | Form fields | Response |
|-------|------|-------------|----------|
| `api/cloud/savetransfer/list` | Account | `VersionCompat`, `Prefix` | `{ items: [ { name, length, createdOn, lastModified } ], truncated }`, names relative to the player's folder, at most 1000 |
| `api/cloud/savetransfer/access` | Account | `VersionCompat`, `Access` (`read`, `write`, `create`, `delete`), `Paths` (1-32) | `{ urls: { "<path>": "<sas url>" }, expiresOn }` |
| `api/cloud/replay/list` | Token only | `VersionCompat`, `Prefix`, `ContinuationToken` | `{ items: [ { isPrefix, name, length, createdOn, lastModified } ], continuationToken }`, one level, at most 500 |
| `api/cloud/replay/access` | `read`: token only; `write`: account | `VersionCompat`, `Access` (`read`, `write`), `Paths` (1-32) | As `savetransfer/access` |
| `api/forumpost` | Token only | `Kind` (`game`, `diagnostic`), `payload_json`, `files[0]` to `files[3]` | Discord's status and body, or the relay's own 400, 429 or 503 |

- **Account** means `UserName` and `Password`, checked by `GameApiAuthenticator` like every other game API; its refusals (403, 412) pass through. The submitted `UserName` must equal the account's ignoring case, and it names the player's folder, so existing blobs stay where the client put them.
- **Containers** are `savetransfers` and `replays` for `VersionCompat` 0, otherwise `savetransfers-<VersionCompat>` and `replays-<VersionCompat>`. Only an authenticated `write` or `create` creates one; a listing of a missing container is empty, and a `read` or `delete` in one is 404. Each creation is logged at Information and reaches Sentry Logs, without the account name (see [website-sentry-logging.md](website-sentry-logging.md) § 4). At most `CloudStorage:MaxContainersPerArea` containers per area exist; beyond that, creation is refused with 400, and the refusal is reported to Sentry as one issue.
- **Blob names** are built on the server: `<UserName>/<path>` for save transfers, `<UserName>/<file name>` for a replay upload, and the full path as given for replay reads and listings. `CloudPathRules` rejects anything structurally dangerous (a leading `/`, `//`, `\`, control characters, `.` or `..` segments, more than 3 segments, more than 512 characters); spaces and non-ASCII letters pass.
- **SAS URLs** cover one blob, HTTPS only, with no start time: `read` 15 minutes (`CloudStorage:ReadSasMinutes`), `write` (create and overwrite) 60 minutes (`CloudStorage:WriteSasMinutes`), `create` (fails if the blob exists; the save-transfer download lock) and `delete` 15 minutes. **A SAS URL is a credential**: it is never logged, only blob names are.
- **Replay uploads need an account.** `replay/access` with `Access=write` and no `UserName` answers 403 `Uploading replays needs a GnollHack account.` Existing blobs under `_Anonymous/` stay readable; registration forbids names starting with `_`.

## 2. Configuration

| Key | Where | Meaning |
|-----|-------|---------|
| `CloudStorage:ServiceUri` | Host settings | The storage account's blob endpoint, `https://<account>.blob.core.windows.net/`. Empty: the cloud endpoints answer 503 `Cloud storage is not configured.` |
| `CloudStorage:ManagedIdentityClientId` | Host settings | The client ID of the site's user-assigned managed identity. Not a secret. Empty: the machine's system-assigned identity |
| `CloudStorage:ConnectionString` | User secrets | **Development only**, for the Azurite emulator. Logged as an error and ignored in any other environment |
| `CloudStorage:ReadSasMinutes`, `WriteSasMinutes`, `MaxContainersPerArea` | `appsettings.json` | 15, 60, 32 |
| `Discord:GameStatusWebhook`, `Discord:DiagnosticWebhook` | User secrets; host settings | The webhook URLs, query string included (a `?thread_id=` for a forum channel keeps working). **Secrets**: never in `appsettings.json`. Empty: that kind answers 503 `Discord posting is not configured.` |
| `Discord:MaxFileBytes`, `Discord:MaxTotalBytes` | `appsettings.json` | 8 MB each by default |
| `GameApiSecurity:CloudAnonymousPerMinute` | `appsettings.json` | 120 per IP on `replay/list` and `replay/access` (policy `CloudAnonymous`) |
| `GameApiSecurity:ForumPostsPerMinute` | `appsettings.json` | 30 per IP on `api/forumpost` (policy `ForumPost`) |
| `GameApiSecurity:ForumPostsGlobalPerMinute` | `appsettings.json` | 120 per kind across all callers, inside the relay |

The save-transfer endpoints use the existing `GameApiFlood` policy. Per-IP limits need real client addresses: see `docs/overseer/security-monitoring.md`.

A missing value never stops the site: it logs one warning at startup and the endpoints answer 503.

**Which credential signs.** Outside Development, always `ManagedIdentityCredential` for the identity the client ID names; the site requests a **user delegation key** (valid one day, refreshed when less than two hours remain) and signs every SAS with it. No key, secret or certificate is stored, and nothing has to be rotated. In Development, the connection string when one is set; otherwise the developer's own Visual Studio or Azure CLI sign-in against `ServiceUri`, which then needs the same role on the account.

## 3. The Two Identities

The test and production sites run on one Azure virtual machine. Each signs with its **own user-assigned managed identity**, assigned to the machine, which holds **Storage Blob Data Contributor** on its own storage account only, at the storage account's scope (generating a delegation key is an account-level action).

| Identity | Role | Site setting |
|----------|------|--------------|
| Production site's | Storage Blob Data Contributor on the production storage account | Production site's `CloudStorage:ManagedIdentityClientId` |
| Test site's | Storage Blob Data Contributor on the test storage account | Test site's `CloudStorage:ManagedIdentityClientId` |

- A test site given the production `ServiceUri` is refused by Azure (403, shown to the client as 502), so test clients cannot reach production saves. A test site given **both** the production client ID and the production address would work: read both values back after setting them.
- The separation protects against a misconfigured site, not against code running on the machine: any process there can ask the metadata endpoint for a token of either identity.
- A role given moments ago can take a few minutes to work. A missing role, an identity not assigned to the machine, or a wrong client ID shows as 502 on every grant, with the cause in Sentry.
- After cut-over, **shared-key access is turned off** on both storage accounts, so no account key works anywhere.

## 4. Breach Procedure

Nothing needs a client release. In order of reach:

1. **Revoke the delegation keys**: `az storage account revoke-delegation-keys --name <account> --resource-group <group>`. Every SAS the site ever issued for that account stops working. Then **recycle that site's application pool**: the site keeps its delegation key in memory for up to a day and would otherwise go on signing with the revoked one. Azure Storage caches keys and role assignments, so revocation is not instant.
2. **Remove the identity's role assignment** on the storage account. The site can then neither sign nor list until the role is given back.
3. **Remove the identity from the virtual machine**, or delete it.

A SAS lives 15 or 60 minutes and covers one blob, so exposure is short anyway.

For a leaked Discord webhook: regenerate it in Discord, put the new URL in the host settings, and recycle the pool.

## 5. The Discord Relay

- **The forwarded payload is rebuilt from an allowlist**: `content` (a string of at most 2000 characters), `attachments` with only `id` (matching a file sent), `filename` and `description` (at most 1024 characters), and `allowed_mentions: { "parse": [] }`, which suppresses every mention. `username`, `avatar_url`, `embeds`, `components`, `thread_name`, `poll`, `tts`, `flags` and everything else are dropped.
- **Attachments**: `files[0]` to `files[3]`, each `application/zip`, `text/plain` or `text/html`, each at most `Discord:MaxFileBytes` and together at most `Discord:MaxTotalBytes`.
- **Discord's limits are honored per webhook.** After a 429 (`Retry-After`), or when `X-RateLimit-Remaining` reaches 0 (`X-RateLimit-Reset-After`), the relay answers 429 itself until the wait has passed and forwards nothing, because Discord restricts an address that keeps making invalid requests. After a 404 the webhook is set aside until the site restarts; after a 401 or 403, for 10 minutes, and either is logged and sent to Sentry without the URL.
- **A webhook URL is a credential.** The relay's named `HttpClient` has its loggers removed, and the Sentry event processor replaces the token of any `/api/webhooks/<id>/<token>` and the `sig` of any SAS URL with `[scrubbed]`. A log entry that would need that scrubbing is not sent to Sentry Logs at all. A request-log row of a post carries the kind, the file count and sizes and Discord's status, never the message or the URL.
- **Raising the attachment limits.** Discord allows 20 MiB per file and 25 MiB per request. The action accepts requests up to 26 MB, and IIS refuses requests above 30,000,000 bytes unless `web.config` raises `maxAllowedContentLength`, so `Discord:MaxFileBytes` and `Discord:MaxTotalBytes` can be raised to about 20 MB by configuration alone.
- **If the relay is abused**: lower `ForumPostsPerMinute` or `ForumPostsGlobalPerMinute` in the host settings. Requiring an account for posts with attachments is the fallback, and is the product owner's call.

## 6. Checking the Server

- `savetransfer/access` with `Access=write` and a test account returns a URL an upload succeeds against, also within a minute of recycling the pool (a freshly requested delegation key signs at once).
- `replay/list` with only the token returns folders.
- `forumpost` with `Kind=game` and a message containing `@everyone` posts without a ping and under the webhook's own name.
- Neither the site's logs nor Sentry contains a webhook token or a `sig=` value.

## 7. If the Server Leaves Azure

The same code works on a machine onboarded to **Azure Arc**, with the system-assigned identity Arc gives it: leave `CloudStorage:ManagedIdentityClientId` empty and give that identity the role. A host with neither would need an app registration with a certificate, which expires and so has to be renewed; it is not supported by the code today.
