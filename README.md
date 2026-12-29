# Annviya API

.NET 8 API for Annviya / StorePilot.

Deploy target: **Render** (Docker). Database: **Neon Postgres**. Images: **Cloudinary**.

Health check: `GET /api/version/health`

## Required Render environment variables

```text
ASPNETCORE_ENVIRONMENT=Production
DATABASE_URL=postgresql://...neon.tech/...?sslmode=require
Jwt__Key=<at least 32 random characters>
Jwt__Issuer=StorePilot
Jwt__Audience=StorePilotClient
FrontendUrl=https://annviyaui.vercel.app
Recaptcha__SecretKey=<secret>
Cloudinary__CloudName=
Cloudinary__ApiKey=
Cloudinary__ApiSecret=
Stripe__SecretKey=sk_test_...
PLATFORM_SETTINGS_ENCRYPTION_KEY=<long random secret>
```

See `RENDER_ENVIRONMENT_VARIABLES.md` for the full matrix.

The matching frontend lives in [annviyaui](https://github.com/ckumar-rs/annviyaui).
