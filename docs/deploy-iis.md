# Deploy to IIS

How to run the Talent Pipeline pilot on a Windows server with IIS. The API and the Angular app ship together: `dotnet publish` builds the Angular app and serves it from `wwwroot`.

## 1. Prepare the server (once)

1. Turn on IIS with these Web Server features:
   - **Application Development › Application Initialization**. Hangfire needs it, see step 4.
   - **Common HTTP Features › HTTP Redirection**, if you will redirect http to https. Or use the URL Rewrite module.
2. Install the **ASP.NET Core 10 Hosting Bundle**, then run `iisreset`.
3. Have SQL Server ready. Express or above works; LocalDB does not work under IIS.
4. Install a TLS certificate for the site's hostname in **Local Computer › Personal**.

## 2. Publish

From the repo root, on a machine with the .NET 10 SDK and Node.js:

```powershell
dotnet publish src/TalentPipeline.Api -c Release -o C:\publish\TalentPipeline
```

The output contains `TalentPipeline.Api.dll`, a generated `web.config`, and the Angular app in `wwwroot`. Copy the folder to the server, for example to `C:\inetpub\TalentPipeline`.

Do not set `Pilot:SpaPath` on the server. When it is empty the app serves `wwwroot`.

## 3. Create the app pool and site

1. **Application pool** (for example `TalentPipeline`):
   - .NET CLR version: **No Managed Code**
   - Advanced settings › **Load User Profile: True**. The sign-in cookie keys are stored in the pool's user profile. Without it, keys live only in memory and every recycle signs everyone out.
2. **Site**:
   - Physical path: the published folder
   - Application pool: the pool above
   - Binding: **https** on 443 with the certificate. Add an http binding only if it redirects to https; the app does not redirect on its own.

## 4. Keep background jobs running

Hangfire runs inside the site. It sends event, meeting and program feedback emails every minute and refreshes participation analytics daily. If IIS shuts the site down when idle, those jobs stop until the next request.

- Application pool › **Start Mode: AlwaysRunning**
- Application pool › **Idle Time-out (minutes): 0**
- Site › Advanced settings › **Preload Enabled: True**

## 5. Database access

The app runs as the pool identity, `IIS APPPOOL\TalentPipeline`. If SQL Server is on another machine, set the pool to run as a domain service account instead and use that account below.

1. Create a SQL Server login for the identity.
2. Either:
   - **Pre-create the database** and add the login as **db_owner** in it, or
   - give the login permission to create databases (`dbcreator`). The app then creates the database on first start.

On every start, the app applies any new migrations and creates the Hangfire tables.

## 6. Configure

Put production settings in `appsettings.Production.json` next to `TalentPipeline.Api.dll`. IIS runs the app in the `Production` environment by default.

```json
{
  "ConnectionStrings": {
    "Pilot": "Server=sql01;Database=TalentPipeline;Integrated Security=True;TrustServerCertificate=True"
  },
  "AllowedHosts": "talent.example.edu",
  "Pilot": {
    "PublicUrl": "https://talent.example.edu",
    "Institution": {
      "Id": "00000000-0000-0000-0000-000000000000",
      "Name": "Example University"
    },
    "Mail": {
      "Host": "smtp-relay.example.edu",
      "Port": 25,
      "From": "Talent Pipeline <no-reply@example.edu>"
    },
    "AdminHandoff": {
      "Path": "C:\\TalentPipeline\\secure\\pilot-admin.txt",
      "RecoveryEmail": "talent-admin@example.edu"
    }
  }
}
```

| Setting | Why it matters |
| --- | --- |
| `ConnectionStrings:Pilot` | The default points at LocalDB, which IIS cannot use. |
| `AllowedHosts` | The default allows only `localhost;127.0.0.1`; any other hostname gets HTTP 400. |
| `Pilot:PublicUrl` | Used in email links and event check-in QR codes. |
| `Pilot:Institution` | Every record is scoped to this institution. Pick the `Id` once and never change it. |
| `Pilot:Mail` | The default is Mailpit on `localhost:1025`. The app sends without SMTP sign-in or TLS, so the relay must accept mail from the server's address. |
| `Pilot:AdminHandoff:Path` | Where the first administrator's temporary password is written. Use a folder the pool identity can write to and only server administrators can read. |

Settings can also be set as environment variables in `web.config`, using `__` for `:`, for example `Pilot__PublicUrl`.

Optional settings, already set in `appsettings.json`:

- `Pilot:Opportunities:ApprovedDomains`: hosts whose job postings count as approved.
- `Pilot:Referrals:MaxOpenRequests`: how many open referral requests a mentee can have.
- `Pilot:Referrals:AttachmentRetentionDays`: how long referral attachments are kept.

### On a dev server

A dev server can skip the real mail relay, the real institution and a public certificate:

- **Mail**: choose one.
  - Write messages to a folder instead of sending them: set `Pilot:Mail:PickupDirectory` to a folder the pool identity can write to, for example `C:\TalentPipeline\mail`. Each email is saved as an `.eml` file you can open in Outlook or a text editor.
  - Or run Mailpit on the server, as on a developer machine. Leave `Pilot:Mail` at its defaults (`localhost:1025`) and read the emails at `http://localhost:8025` on the server.
- **Institution**: the synthetic institution in `appsettings.json` is fine. Use a separate database for the real pilot, because the institution `Id` must not change once data exists.
- **Certificate**: a certificate from your internal certificate authority, or a self-signed one, is enough. Browsers will warn about a self-signed certificate. Plain http also works on a closed network; sign-in cookies are then sent unencrypted.
- **Database**: SQL Server Express on the same server is enough. LocalDB still does not work under IIS.
- `AllowedHosts` and `Pilot:PublicUrl` still need the dev server's hostname, or the site returns HTTP 400 and email links point at localhost.

Example `appsettings.Production.json` for a dev server:

```json
{
  "ConnectionStrings": {
    "Pilot": "Server=.\\SQLEXPRESS;Database=TalentPipelineDev;Integrated Security=True;TrustServerCertificate=True"
  },
  "AllowedHosts": "talent-dev.example.edu",
  "Pilot": {
    "PublicUrl": "https://talent-dev.example.edu",
    "Mail": {
      "PickupDirectory": "C:\\TalentPipeline\\mail"
    },
    "AdminHandoff": {
      "Path": "C:\\TalentPipeline\\secure\\pilot-admin.txt"
    }
  }
}
```

## 7. First start

1. Start the site and browse to `https://<host>/sign-in`. The first request creates the database tables and the `pilot-admin` account.
2. Read the temporary password from the handoff file.
3. Sign in as `pilot-admin`. You are asked to change the password straight away.
4. Delete the handoff file.

To issue a new temporary password, for example when it was lost, set `Pilot:AdminHandoff:ReissueOnStartup` to `true`, recycle the pool once, then set it back to `false`.

## Updating

1. Publish a new build.
2. Stop the app pool, or drop an `app_offline.htm` into the site folder.
3. Copy the new files over the old ones, keeping `appsettings.Production.json`.
4. Start the pool. Migrations run on start.

Users stay signed in across updates: the cookie keys live in the pool's profile and the application name is fixed in `Program.cs`.

## Backups

Resumes, referral attachments and all records are stored in SQL Server. Back up the database. The site folder holds no data apart from the handoff file.

## Troubleshooting

| Symptom | Check |
| --- | --- |
| HTTP 500.19 or 500.31 | The Hosting Bundle is missing or was installed before IIS. Reinstall it and run `iisreset`. |
| HTTP 400 "Bad Request – Invalid Hostname" | `AllowedHosts` does not list the hostname. |
| HTTP 500.30, app failed to start | Usually the database connection. Set `stdoutLogEnabled="true"` in `web.config`, create a `logs` folder the pool can write to, and read the log. |
| Everyone is signed out after a recycle | **Load User Profile** is off. |
| Feedback emails arrive late or not at all | Check the step 4 settings and the mail relay. |
| Email links point at localhost | `Pilot:PublicUrl` is not set. |

## Not ready for a production launch

These need code changes, not configuration:

- **Mail** supports only an unauthenticated relay: there are no SMTP username, password or TLS settings.
- **Bob** is a stand-in. `DeterministicBobPostingProvider` returns fixed results; the IBM Bob integration in the spec is not connected.
