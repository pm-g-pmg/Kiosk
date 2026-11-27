# Deploying the backend

The same build runs anywhere .NET 8 runs. Pick one of the options below. **Option A is recommended
for running online.**

All options share three rules:

1. **HTTPS only.** The PCs refuse to talk to a backend that isn't `https://`, because Techloq profile
   passwords travel over this link.
2. **Protect the key ring.** Techloq passwords are encrypted with a *key ring*, and the key ring itself
   must be encrypted. Use a certificate, Azure Key Vault, or Windows DPAPI. Without one, the dashboard
   shows a warning. **Back up whatever protects it.** If it is lost, every Techloq password has to be
   re-entered.
3. **Two-factor sign-in is required for operators by default** (`Admin:Require2FA`). The first
   operator comes from `Admin:InitialUsername` and `Admin:InitialPassword`. Remove both after the
   first sign-in; the dashboard reminds you.

## Configuration reference

Set these in `appsettings.json` or as environment variables. In environment variables, `:` becomes
`__`, for example `Database__Provider`.

| Setting | Values |
|---|---|
| `Database:Provider` | `Sqlite` (default), `Postgres`, `SqlServer` |
| `ConnectionStrings:Kiosk` | SQLite: `Data Source=/path/kiosk.db`<br>Postgres: `Host=…;Database=kiosk;Username=…;Password=…`<br>SQL Server / Azure SQL: the usual connection string |
| `DataProtection:KeyStore` | `Database` (default; the key ring lives in the database, so it works in stateless containers) or `FileSystem` (+ `DataProtection:KeyDirectory`) |
| Key-ring protection, first match wins | `DataProtection:AzureKeyVaultKeyId` (a Key Vault key URI; uses managed identity)<br>`DataProtection:CertificateBase64` + `CertificatePassword`<br>`DataProtection:CertificatePath` + `CertificatePassword`<br>Windows DPAPI (automatic on Windows) |
| `Admin:Require2FA` | `true` (default) |
| `UseForwardedHeaders` | `true` when behind a reverse proxy or load balancer. Only when the app is reachable *only* through it. |
| `Kiosk:*` | Starting values for the **Settings** page. After the first start, change them in the console instead. |

Operator-adjustable values are edited on the console's **Settings** page, with no restart needed:

- session length;
- idle timeout and warning;
- lockout;
- network-loss grace;
- whether one patron may use several PCs at once.

The database tables are created automatically on first start.

---

## A. Online with Docker Compose (any VPS or cloud VM): recommended

This runs the app, PostgreSQL and Caddy, which provides automatic HTTPS from Let's Encrypt. It suits
any provider that gives you a small Linux VM, such as Hetzner, DigitalOcean, AWS Lightsail, Azure or a
Google VM. 1 vCPU and 1 GB RAM is plenty.

```bash
git clone <this repo> && cd <repo>/deploy/backend
./make-keyring-cert.sh >> .env.tmp        # creates keyring.pfx — BACK IT UP with its password
cp .env.example .env && nano .env         # set KIOSK_DOMAIN, POSTGRES_PASSWORD, ADMIN_PASSWORD,
                                          # paste the two KEYRING_* lines from .env.tmp
rm .env.tmp
docker compose up -d
```

Before running it:

- Point the DNS name at the server.
- Open ports 80 and 443.

Then:

1. Browse to `https://KIOSK_DOMAIN`.
2. Sign in and set up two-factor sign-in.
3. Delete `ADMIN_PASSWORD` from `.env` and run `docker compose up -d` again.

**Backups.** Back up the database regularly:

```bash
docker compose exec db pg_dump -U kiosk kiosk > backup.sql
```

Keep `keyring.pfx` and its password safe, separately from the database backups.

**Updates.** Run `git pull && docker compose up -d --build`.

## B. Azure App Service (managed, no server to maintain)

1. Create an **Azure Database for PostgreSQL (Flexible Server)** or an **Azure SQL** database.
2. Create a **Key Vault** with an RSA key, and an **App Service** (Linux, .NET 8) with a
   system-assigned managed identity. Grant that identity *Key Vault Crypto User* on the vault.
3. Deploy: `dotnet publish src/Kiosk.Backend -c Release -o out`, then use zip deploy, or the
   container from option A.
4. In App Service → Configuration, set:

   | Setting | Value |
   |---|---|
   | `Database__Provider` | `Postgres` (or `SqlServer`) |
   | `ConnectionStrings__Kiosk` | `…` |
   | `DataProtection__AzureKeyVaultKeyId` | `https://<vault>.vault.azure.net/keys/<key>` |
   | `UseForwardedHeaders` | `true` |
   | `Admin__InitialUsername` | `…` |
   | `Admin__InitialPassword` | `…` (remove after the first sign-in) |

5. Turn on **HTTPS only**. Optionally add a custom domain with a free managed certificate.

Other clouds work the same way. For AWS App Runner or Elastic Beanstalk, or Google Cloud Run, use the
container from option A and pass the certificate as `DataProtection__CertificateBase64` from the
provider's secret manager.

## C. A Windows PC or server in the café

1. Install the **.NET 8 Hosting Bundle**.
2. Copy `publish\Backend` to `C:\CafeKioskBackend`.
3. Run it as a Windows service:

   ```powershell
   New-Service KioskBackend -BinaryPathName '"C:\Program Files\dotnet\dotnet.exe" "C:\CafeKioskBackend\Kiosk.Backend.dll"' -StartupType Automatic
   ```

   Or host it in IIS: create a site pointing at the folder, with the app pool set to *No Managed
   Code*.

4. The key ring is protected automatically with Windows DPAPI. SQLite (the default) is fine for one
   café.
5. HTTPS: use IIS with a certificate. If the PCs only reach it on the LAN, an internal CA certificate
   trusted by the PCs is fine; otherwise use a public certificate (win-acme gives free Let's Encrypt
   certificates for IIS).
6. Set environment variables for the service, or create `appsettings.Local.json` next to the DLL.

## D. A Linux server without Docker

1. Install the .NET 8 runtime.
2. Copy `publish/Backend` to `/opt/kiosk-backend`.
3. Use `deploy/backend/kiosk-backend.service`, which is a systemd unit (`Type=notify` is supported).
4. Put the settings in `/etc/kiosk-backend.env` with `chmod 600`:
   - `Database__Provider` and `ConnectionStrings__Kiosk`
   - `DataProtection__CertificatePath` pointing to a `.pfx` made with `make-keyring-cert.sh`
   - `ASPNETCORE_URLS=http://127.0.0.1:5080`
   - `UseForwardedHeaders=true`
5. Put nginx or Caddy in front for HTTPS.

## Pointing the PCs at the backend

On each PC, run `install-agent.ps1 -BackendUrl https://<your backend>/`. The agent reaches the backend
with its machine key over HTTPS, outbound only. Nothing on the PCs needs to be reachable from the
internet.

## Security checklist for an online console

- [ ] HTTPS with a valid certificate. HSTS is sent automatically.
- [ ] Every operator has two-factor sign-in (the Admins page shows who doesn't).
- [ ] `Admin:InitialPassword` removed after the first start.
- [ ] Key-ring protection configured, and the certificate or Key Vault key backed up.
- [ ] Database backups scheduled and restore-tested.
- [ ] Optional: restrict `/` (the console) to your café's IP or a VPN at the proxy, while leaving
      `/api/machine/*` open to the PCs.
