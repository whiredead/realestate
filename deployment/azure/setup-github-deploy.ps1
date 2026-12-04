# ONE-TIME set-up, run once by an Azure admin (Owner or User Access Administrator on the apps):
#   az login
#   powershell -ExecutionPolicy Bypass -File .\deployment\azure\setup-github-deploy.ps1
#
# It lets the GitHub pipelines of whiredead/realestate and whiredead/realestateFront deploy from
# their main branch WITHOUT any secret or publish profile (OpenID Connect):
#   1. creates an Azure identity "sam-github-deploy" that holds no password at all;
#   2. tells Azure to trust GitHub runs of the main branch of the two repositories as that identity;
#   3. allows that identity to deploy the two web apps, nothing else (role "Website Contributor").
# It also fixes the API's settings: real token issuer/audience, no detailed errors in production.
#
# At the end it prints AZURE_CLIENT_ID: put it in both workflow files (env AZURE_CLIENT_ID).
param(
    [string]$Owner = "whiredead",
    [string[]]$Repos = @("realestate", "realestateFront"),
    [string[]]$Apps = @("app-gpia1539-project", "app-gpia1539-web"),
    [string]$IdentityName = "sam-github-deploy",
    # GitHub now identifies repositories with numeric ids in the token subject
    # ("repo:owner@ownerId/name@repoId:..."). Owner id and repository ids, from a failed run's
    # error message or https://api.github.com/repos/<owner>/<repo> (field "id").
    [string]$OwnerId = "93096788",
    [hashtable]$RepoIds = @{ "realestate" = "1311195472"; "realestateFront" = "1311196007" }
)
$ErrorActionPreference = "Stop"

$sub = az account show --query id -o tsv
Write-Host "Subscription: $sub"

# 1. The identity (an app registration with no credential: GitHub's token is its only proof).
$appId = az ad app list --display-name $IdentityName --query "[0].appId" -o tsv
if (-not $appId) { $appId = az ad app create --display-name $IdentityName --query appId -o tsv }
$sp = az ad sp list --filter "appId eq '$appId'" --query "[0].id" -o tsv
if (-not $sp) { $sp = az ad sp create --id $appId --query id -o tsv }

# 2. Trust GitHub runs from the main branch of each repository (and the "production" environment the jobs use).
$existing = az ad app federated-credential list --id $appId --query "[].name" -o tsv
foreach ($repo in $Repos) {
    $prefixes = @("repo:$Owner/${repo}")
    if ($RepoIds.ContainsKey($repo)) { $prefixes += "repo:$Owner@$OwnerId/${repo}@$($RepoIds[$repo])" }
    else { Write-Warning "No id for ${repo}: add it with -RepoIds @{ '${repo}' = '<id>' } (see the run error message)" }
    $subjects = foreach ($prefix in $prefixes) { "${prefix}:ref:refs/heads/main"; "${prefix}:environment:production" }
    foreach ($subject in $subjects) {
        $name = ($subject -replace "[^A-Za-z0-9-]", "-").ToLower()
        if ($name.Length -gt 120) { $name = $name.Substring(0, 120) }
        if ($existing -contains $name) { continue }
        $body = @{ name = $name; issuer = "https://token.actions.githubusercontent.com"; subject = $subject; audiences = @("api://AzureADTokenExchange") } | ConvertTo-Json -Compress
        $file = New-TemporaryFile
        Set-Content -Path $file -Value $body -Encoding utf8
        az ad app federated-credential create --id $appId --parameters "@$file" | Out-Null
        $failed = $LASTEXITCODE -ne 0
        Remove-Item $file
        if ($failed) { throw "Could not add the trusted entry $subject" }
        Write-Host "Trusted: $subject"
    }
}

# 3. Deploy rights on the two apps only.
foreach ($app in $Apps) {
    $id = az webapp list --query "[?name=='$app'].id | [0]" -o tsv
    if (-not $id) { throw "Web app $app not found in subscription $sub" }
    az role assignment create --assignee-object-id $sp --assignee-principal-type ServicePrincipal --role "Website Contributor" --scope $id | Out-Null
    Write-Host "Can deploy: $app"
}

# API settings: real issuer/audience (were placeholders), no detailed errors shown to visitors.
$api = az webapp list --query "[?name=='app-gpia1539-project'] | [0].{rg:resourceGroup}" -o tsv
az webapp config appsettings set -g $api -n app-gpia1539-project --settings `
    JwtSettings__Issuer=samiss JwtSettings__Audience=samaud ASPNETCORE_DETAILEDERRORS=false | Out-Null
Write-Host "API settings updated."

# What Azure now trusts: the pipelines' subjects must appear here exactly.
Write-Host ""
Write-Host "Trusted subjects:"
az ad app federated-credential list --id $appId --query "[].subject" -o tsv | ForEach-Object { Write-Host "  $_" }

Write-Host ""
Write-Host "AZURE_CLIENT_ID = $appId"
Write-Host "Put this value in .github/workflows/deploy-api.yml and in realestateFront/.github/workflows/deploy-web.yml."
