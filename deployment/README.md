# Deployment

The API runs on the Azure web app `app-gpia1539-project`.

| File | Purpose |
|---|---|
| `azure/setup-github-deploy.ps1` | One-time Azure set-up, run by an Azure admin, that lets the GitHub pipelines of both repositories deploy without any secret or publish profile (OpenID Connect). |

Deploying: every push to `main` touching the API runs `.github/workflows/deploy-api.yml` (GitHub
requires workflows to stay in `.github/workflows`). The API applies its pending database migrations
itself when it starts. A deploy can also be started by hand from the repository's Actions tab
("Deploy API" → Run workflow).
