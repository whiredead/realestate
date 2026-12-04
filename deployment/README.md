# Deployment

Everything needed to put the API online.

| File | Purpose |
|---|---|
| `azure/deploy-api.ps1` | Manual deploy to the Azure web app `app-gpia1539-project` from a developer machine (needs the app's publish profile; `-Migrate` also applies pending migrations, which the API otherwise does itself at start-up). |
| `azure/setup-github-deploy.ps1` | One-time Azure set-up, run by an Azure admin, that lets the GitHub pipelines deploy without any secret (OpenID Connect). |

Automatic deploy: every push to `main` touching the API runs `.github/workflows/deploy-api.yml`
(GitHub requires workflows to stay in `.github/workflows`).

Manual deploy, from the repository root:

```
powershell -ExecutionPolicy Bypass -File .\deployment\azure\deploy-api.ps1
```
