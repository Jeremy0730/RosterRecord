# Android HTTP API integration — Task Reminder Server

Use this document to wire an Android app to the reminder server.
The app creates and manages reminders over HTTPS. Due notifications are still
delivered through Telegram (not by the Android app).

**Public base URL:** `https://reminders.jianlongchen.com`

---

## 1. Configuration to add in the Android app

Add these as `BuildConfig` fields, `local.properties`, or a private config
module. **Do not commit the API key to a public git repo.**

| Key | Example | Required | Notes |
| --- | --- | --- | --- |
| `REMINDER_BASE_URL` | `https://reminders.jianlongchen.com` | Yes | No trailing slash. Always HTTPS. |
| `REMINDER_API_KEY` | *(value of `API_KEY` in server `.env`)* | Yes | Sent on every `/api/...` request. |
| `REMINDER_CHANNEL` | `telegram` | Yes | Owner channel; keeps Telegram delivery. |
| `REMINDER_USER_ID` | `7963975053` | Yes | Telegram numeric user id (string). |
| `REMINDER_CHAT_ID` | same as `USER_ID` | Yes | Where pushes go; usually equals user id. |

### Networking

- Use **HTTPS only**. Cleartext / `usesCleartextTraffic` is **not** required.
- Set read/write/call timeouts to **at least 60 seconds** for
  `POST /api/reminders/parse` (server calls Gemini; text is usually faster,
  but can be slow under load).
- Attach a shared OkHttp/Retrofit interceptor that adds:
  - `X-API-Key: <REMINDER_API_KEY>`
  - `Content-Type: application/json` on bodies
  - `Accept: application/json`

### What the app should / should not do

| Do | Do not |
| --- | --- |
| Send natural language to `/api/reminders/parse` | Parse “明天 / 3点 / 提前1小时” on device |
| List / done / delete via HTTP | Expect the app to push due notifications |
| Show `due_at` converted from UTC to local time | Treat `due_at` as local without conversion |
| Surface HTTP `detail` on 422 to the user | Ignore error bodies |

---

## 2. Auth

Every path under `/api/` requires:

```http
X-API-Key: <REMINDER_API_KEY>
```

| Status | Meaning |
| --- | --- |
| `401` | Missing or wrong API key |
| `200` / `201` / `204` | Success (see each endpoint) |
| `422` | Validation / parse failure; body has `detail` (string) |
| `404` | Reminder or user not found |

`GET /health` does **not** require the key (public liveness). Do not use it as
auth. Optional probe only:

```http
GET https://reminders.jianlongchen.com/health
→ {"status":"ok","channels":["telegram"]}
```

---

## 3. Primary endpoint: create from natural language

**This is the main API for the Android app.**

```http
POST /api/reminders/parse
Content-Type: application/json
X-API-Key: <REMINDER_API_KEY>
```

### Request body

```json
{
  "text": "明天3点开会，提前1小时提醒我",
  "channel": "telegram",
  "user_id": "7963975053",
  "chat_id": "7963975053"
}
```

| Field | Type | Required | Description |
| --- | --- | --- | --- |
| `text` | string | Yes | Free-form Chinese/English (1–4000 chars). Must imply a date. |
| `channel` | string | Yes | Use `telegram`. |
| `user_id` | string | Yes | Telegram user id. |
| `chat_id` | string | No | Defaults to `user_id`. Delivery target for advance notices / fallback. |
| `language` | string | No | `zh` / `en` (or `zh-CN` → `zh`). Optional seed if Gemini is unsure. |
| `notifications` | array | No | Custom delivery plan. **Ignored** if `text` itself asks for advance notice. |

### Advance-notice rules (same as Telegram)

- Text says “提前1小时提醒我” → only that early notice, to `chat_id`.
- Text says “提前1小时和到点都提醒” → early + on-time.
- No advance notice in text → user's saved default plan; if none, one on-time
  notice to `chat_id`.

### Success

- Status: `201`
- Body: reminder object (see §5).

### Failure

- `422` with `{"detail":"..."}` — e.g. no date found, Gemini busy, bad channel.

### cURL example

```bash
curl -s -X POST https://reminders.jianlongchen.com/api/reminders/parse \
  -H "X-API-Key: YOUR_API_KEY" \
  -H "Content-Type: application/json" \
  -d '{
    "text": "明天3点开会，提前1小时提醒我",
    "channel": "telegram",
    "user_id": "YOUR_TELEGRAM_ID",
    "chat_id": "YOUR_TELEGRAM_ID"
  }'
```

### Kotlin (OkHttp) sketch

```kotlin
val baseUrl = BuildConfig.REMINDER_BASE_URL // https://reminders.jianlongchen.com
val body = """
  {
    "text": ${JSONObject.quote(userInput)},
    "channel": ${JSONObject.quote(BuildConfig.REMINDER_CHANNEL)},
    "user_id": ${JSONObject.quote(BuildConfig.REMINDER_USER_ID)},
    "chat_id": ${JSONObject.quote(BuildConfig.REMINDER_CHAT_ID)}
  }
""".trimIndent()

val request = Request.Builder()
    .url("$baseUrl/api/reminders/parse")
    .addHeader("X-API-Key", BuildConfig.REMINDER_API_KEY)
    .addHeader("Content-Type", "application/json")
    .post(body.toRequestBody("application/json".toMediaType()))
    .build()

// timeouts: connect 15s, read/write/call ≥ 60s
```

---

## 4. Other endpoints the app may need

### 4.1 Create with explicit time (optional)

Use when the app already has a structured date/time.

```http
POST /api/reminders
```

```json
{
  "title": "开会",
  "notes": "",
  "due_at": "2026-10-20T15:00",
  "channel": "telegram",
  "user_id": "7963975053",
  "chat_id": "7963975053",
  "language": "zh"
}
```

- `due_at`: `YYYY-MM-DD` or ISO-8601. Date-only uses the user's default time of day.
- Naive times are interpreted in the **user's timezone** on the server.
- Success: `201` + reminder object.

Optional `notifications`:

```json
"notifications": [
  {"channel": "telegram", "chat_id": "7963975053", "lead": "1h"},
  {"channel": "telegram", "chat_id": "7963975053", "lead": "0"}
]
```

`lead`: `0` (on time), `30m`, `2h`, `1d`, etc.

### 4.2 List reminders

```http
GET /api/reminders?status=pending&channel=telegram&user_id=7963975053
```

Success `200`:

```json
{
  "items": [ /* reminder objects */ ]
}
```

Query params (all optional): `status` (`pending`|`done`|`cancelled`),
`channel`, `user_id`.

### 4.3 Get one

```http
GET /api/reminders/{id}
→ 200 + reminder
```

### 4.4 Update (e.g. mark done)

```http
PATCH /api/reminders/{id}
Content-Type: application/json
```

```json
{ "status": "done" }
```

Other patchable fields: `title`, `notes`, `due_at`, `channel`, `user_id`,
`language`, `notifications`.

Success: `200` + reminder.

### 4.5 Delete

```http
DELETE /api/reminders/{id}
→ 204 (empty body)
```

---

## 5. Reminder JSON shape

All timestamps are **UTC** (ISO-8601 with offset, e.g. `+00:00`).

```json
{
  "id": 1,
  "title": "开会",
  "notes": "",
  "due_at": "2026-10-16T05:30:00+00:00",
  "time_specified": true,
  "status": "pending",
  "channel": "telegram",
  "user_id": "7963975053",
  "language": "zh",
  "notifications": [
    {
      "id": 10,
      "channel": "telegram",
      "chat_id": "7963975053",
      "lead_seconds": 3600,
      "notified_at": null
    }
  ],
  "created_at": "2026-10-16T00:00:00+00:00",
  "updated_at": "2026-10-16T00:00:00+00:00"
}
```

| Field | Notes |
| --- | --- |
| `time_specified` | `false` if only a date was given (default clock time applied). |
| `lead_seconds` | `0` = on time; `3600` = 1 hour before. |
| `notified_at` | `null` until that notification is sent. |
| `language` | `zh` / `en` / … — language of confirmations & pushes. |

---

## 6. Suggested Android UX flow

1. User types or speaks a sentence in the app (e.g. “后天上午10点交报告”).
2. App calls `POST /api/reminders/parse` with `text` + channel/user/chat config.
3. On `201`, show `title` + local-formatted `due_at`; refresh list.
4. List screen: `GET /api/reminders?status=pending&channel=...&user_id=...`.
5. Swipe/button “Done”: `PATCH` with `{"status":"done"}`.
6. Delete: `DELETE /api/reminders/{id}`.
7. Due alerts arrive in **Telegram**, not as Android FCM (unless you add that later).

---

## 7. Interactive API docs

Browser: [https://reminders.jianlongchen.com/docs](https://reminders.jianlongchen.com/docs)

In Swagger UI, use “Authorize” / add header `X-API-Key` before trying `/api` routes.

---

## 8. Checklist for the Android Cursor agent

- [ ] Add `REMINDER_BASE_URL`, `REMINDER_API_KEY`, `REMINDER_CHANNEL`,
      `REMINDER_USER_ID`, `REMINDER_CHAT_ID` to app config / BuildConfig.
- [ ] HTTPS client with `X-API-Key` interceptor; timeouts ≥ 60s for parse.
- [ ] Implement create via `POST /api/reminders/parse` (natural language).
- [ ] Implement list / done / delete against `/api/reminders`.
- [ ] Parse UTC `due_at` to the device timezone for display.
- [ ] Show `detail` from 401/422 responses to the user.
- [ ] Do **not** implement on-device date extraction for creation.
- [ ] Do **not** commit the real API key to the public repository.
