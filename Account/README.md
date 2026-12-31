# RS's account
One login for all of RS's apps, on RS's own Cloudflare. Grim is the first app that uses it.

- **Worker** (`cloud/src/worker.js`) with a **D1** database (`rs-account`): one account, the devices signed in, and which revision of each app's data counts.
- **R2** (bucket `rs-account`): the data itself, one object for each revision, `app/key/revision`. Old revisions are deleted.
- One account per service. An app only reaches its own data.

## Put it online
Run `cloud\deploy.bat`. It asks you to sign in to Cloudflare, makes the database and the bucket, and shows the **address** and a **setup code**.
Make the account in Grim: click your picture at the bottom left, then **Create account**. Run `deploy.bat` again to update the service; the account stays.

**Forgotten password:** in Grim, **Sign in › Forgot password?** with the recovery code that was shown when the account was made. It works once, and a new one is shown.
Every device has to sign in again; the data stays. If the recovery code is gone too, nobody can open what is online. Start over with the setup code
(`curl -d '{"setup":"CODE"}' ADDRESS/v1/reset`), make a new account, and sync from a PC that still has the setup. This deletes the online data of **every** app.
A lost setup code: `deploy.bat -NewCode`.

**Cost:** made for Cloudflare's free plan. R2 is free up to 10 GB and charges above that, so the service refuses more than 5 GB in all (`MAX_ALL`), and 50 MB for one item.

## Connect another app
Everything is JSON over HTTPS under `/v1/`. An error is `{"error": "..."}`.

| Request | Sends | Answer |
|---|---|---|
| `POST signup` | `setup, name, salt, key, vault, recovery, spare` | 201 · `wrong-code` · `exists` |
| `POST salt` | `name` | `salt` |
| `POST login` | `name, key, app, device` | `token, vault` · `wrong-login` · `too-many` |
| `POST recover` | `name, code` | `spare` · `wrong-recovery` |
| `POST password` | `name, code`, and new `salt, key, vault, recovery, spare` | `wrong-recovery` |
| `POST logout` | token | |
| `GET data/KEY` | token | `revision, about, size, at` · 404 |
| `GET data/KEY/content` | token | the bytes, `X-Revision` |
| `PUT data/KEY` | token, `If-Match: revision` or `none`, `X-About`, the bytes (50 MB at most) | `revision, at` · 412 `changed` · 507 `full` |
| `DELETE data/KEY` | token | |

The token goes in `Authorization: Bearer`. `app` and `KEY` are lower-case letters, digits and `-` (`KEY` also `.` and `_`).

The keys, the same in every app (`OwnAccount.cs` is the example):
1. `name`: trimmed, NFKC, lower case. `password`: NFKC, UTF-8. `salt`: 16 random bytes, base64.
2. `master = PBKDF2-SHA256(password, salt, 600000, 32 bytes)`
3. `HKDF-SHA256(master, no salt, info "rs-account:sign-in")` in lower-case hex is `key`. The one with info `rs-account:vault` stays on the device.
4. `vault` is the account's random 32-byte key, locked with that second key. Each app's own key is `HKDF-SHA256(account key, info "rs-account:app:NAME")`. Keep only that one.
5. The recovery code is 25 letters and digits, used without dashes and in upper case. `HKDF-SHA256(code, info "rs-account:recovery")` in hex is `recovery` (and `code`, to use it).
   `spare` is the account key once more, locked with `HKDF-SHA256(code, info "rs-account:spare")`.
6. Locked means AES-256-GCM: 12-byte nonce, data, 16-byte tag. The additional data says what it is: `vault`, `spare`, or in Grim `setup` and `setup:about`.

## Game details
Optional: Grim shows details from IGDB and GameBrain and prices from GG.deals, asked for by `cloud/src/games.js` with your own keys, so that no key is in Grim. All are free for
non-commercial use. Make an app at [dev.twitch.tv/console/apps](https://dev.twitch.tv/console/apps) (redirect URL `http://localhost`, client type **Confidential**), then run
`deploy.bat -Games` and paste its client ID and secret, the GameBrain key and the GG.deals key ([gg.deals/api](https://gg.deals/api/)). Enter skips one. Each is tried before it's saved in Cloudflare.

Answers are kept in D1 (table `games`) for 30 days, "no such game" for 7, and prices for 3 hours. GameBrain's free plan has 50 tokens a day, so at most 40 questions go there each day.

| Request | Answer |
|---|---|
| `GET games/igdb?steam=ID`, `?id=ID` or `?name=NAME` | `games`: IGDB's own entries · 503 `no-key`, `bad-key` · 429 `limit` · 502 `source-down` |
| `GET games/gamebrain?name=NAME` or `?id=ID` | `games`: GameBrain's own entries · the same errors |
| `GET games/ggdeals?steam=ID` or `?slug=SLUG` | `games`: GG.deals' own entry, US prices · the same errors |

All need the token.

## Google
Optional: a second way into the same account, without the password. In Google Cloud make an OAuth client of the type **Web application** with the redirect URI
`ADDRESS/v1/google/back`, then run `deploy.bat -Google` and paste the client ID and secret. To sign in, Google is only asked who it is (`openid email`); nothing goes to Google Drive.

Google can't open `vault`, so with Google connected the service keeps the account key itself (table `google`). Whoever gets into the Cloudflare account could then read the data.
`DELETE google` forgets it.

How an app signs in:
1. Make a random `secret`, listen on a port of `127.0.0.1`, and open `ADDRESS/v1/google/start?port=PORT&check=SHA256-HEX-OF-SECRET` in the browser.
2. The browser comes to `http://127.0.0.1:PORT/?ticket=...` (or `?error=`). A ticket is good for 5 minutes, and only with its `secret`.

| Request | Sends | Answer |
|---|---|---|
| `GET google` | | `ready`; with a token: `email` or null |
| `POST google/login` | `ticket, secret, app, device` | `token, name, open` · `old-ticket` · `not-connected` · `no-account` · `wrong-google` |
| `POST google/signup` | as `signup` without `name`, and `ticket, secret, open` | 201 `name` · as `signup` |
| `POST google/connect` | `name, key, ticket, secret, open` | `email` · `wrong-login` · `old-ticket` |
| `DELETE google` | token | |

`open` is the account key in base64. The one signed up with Google has the Google address as its name, and a recovery code like any other.

## Google Drive
Optional: an app can read the person's Drive (`drive.readonly`), such as the songs on Grim's Music page. It uses the same OAuth client and redirect URI as signing in. In the same Google Cloud project:
1. Turn on the **Google Drive API**: [console.cloud.google.com/apis/library/drive.googleapis.com](https://console.cloud.google.com/apis/library/drive.googleapis.com).
2. **Google Auth Platform › Audience › Publish app**. In *Testing*, Google ends the connection after 7 days. For your own use the app needs no review; Google then
   says that it hasn't verified the app: **Advanced › Go to …**.

The service keeps nothing of it: the app gets the lasting key and stores it itself; the service only adds the client secret when the app needs a new key for an hour.

| Request | Sends | Answer |
|---|---|---|
| `GET google` without a token | | `drive`: whether this works here |
| `POST google/drive` | token, `ticket, secret` (from `google/start` with `&for=drive`) | `refresh, access, seconds` · `old-ticket` · `no-drive` (not allowed by the person) |
| `POST google/drive/refresh` | token, `refresh` | `access, seconds` · 409 `drive-off` (ended by Google or the person) |
