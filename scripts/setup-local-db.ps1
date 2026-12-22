<#
.SYNOPSIS
    Prepares the local PostgreSQL for OpsCompass development (Windows PowerShell 5 or later).

.DESCRIPTION
    1. Creates (or updates) the "opscompass" role and the "opscompass" database.
    2. Stores the API connection string and a random JWT signing key in .NET user-secrets (outside the repository).
    3. Sets the OPSCOMPASS_TEST_CONNECTION user environment variable for the integration tests.
    Passwords are typed at a hidden prompt, never written in a command, and are never saved in the repository.
    It is safe to run again: the role password is simply replaced.
#>
[CmdletBinding()]
param(
    [string]$HostName = "localhost",
    [int]$Port = 5432,
    [string]$AdminUser = "postgres",
    [string]$AppRole = "opscompass",
    [string]$Database = "opscompass"
)

$ErrorActionPreference = "Stop"

function ConvertTo-PlainText([System.Security.SecureString]$Secure) {
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($Secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr) }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

foreach ($tool in @("psql", "dotnet")) {
    if (-not (Get-Command $tool -ErrorAction SilentlyContinue)) {
        throw "'$tool' was not found in PATH. Open a NEW PowerShell window after installing it."
    }
}

$repoRoot = Split-Path -Parent $PSScriptRoot
$apiProject = Join-Path $repoRoot "src\OpsCompass.Api"

$adminPassword = ConvertTo-PlainText (Read-Host "Password of the PostgreSQL '$AdminUser' user (set during installation)" -AsSecureString)
$appPassword = ConvertTo-PlainText (Read-Host "NEW password for the '$AppRole' role (you choose it, 12+ characters recommended)" -AsSecureString)

if ($appPassword.Length -lt 8) { throw "Choose a password with at least 8 characters." }
if ($appPassword -match '["\\]') { throw "Do not use double quotes or backslashes in the password." }

# psql variables: :'name' is a safely quoted literal and :"name" a safely quoted identifier.
$sql = @'
SELECT format('CREATE ROLE %I LOGIN CREATEDB PASSWORD %L', :'app_role', :'app_pw')
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = :'app_role') \gexec
ALTER ROLE :"app_role" WITH LOGIN CREATEDB PASSWORD :'app_pw';
SELECT format('CREATE DATABASE %I OWNER %I', :'db', :'app_role')
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = :'db') \gexec
'@

$env:PGPASSWORD = $adminPassword
try {
    $sql | & psql -h $HostName -p $Port -U $AdminUser -d postgres -v ON_ERROR_STOP=1 -q `
        -v "app_role=$AppRole" -v "app_pw=$appPassword" -v "db=$Database" -f -
    if ($LASTEXITCODE -ne 0) { throw "psql failed (exit code $LASTEXITCODE). Check the postgres password and that the service is running." }
}
finally {
    Remove-Item Env:\PGPASSWORD -ErrorAction SilentlyContinue
}

$connection = "Host=$HostName;Port=$Port;Database=$Database;Username=$AppRole;Password=$appPassword"
$testConnection = "Host=$HostName;Port=$Port;Database=postgres;Username=$AppRole;Password=$appPassword"

& dotnet user-secrets set "ConnectionStrings:Default" $connection --project $apiProject | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet user-secrets failed (exit code $LASTEXITCODE)." }

# A random 48-byte key for signing JWTs on this machine only. Running the script again replaces it.
$keyBytes = New-Object byte[] 48
[System.Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($keyBytes)
$jwtKey = [Convert]::ToBase64String($keyBytes)
& dotnet user-secrets set "Jwt:SigningKey" $jwtKey --project $apiProject | Out-Null
if ($LASTEXITCODE -ne 0) { throw "dotnet user-secrets failed for the JWT key (exit code $LASTEXITCODE)." }

[Environment]::SetEnvironmentVariable("OPSCOMPASS_TEST_CONNECTION", $testConnection, "User")

Write-Host ""
Write-Host "Done. Database '$Database' and role '$AppRole' are ready."
Write-Host "Open a NEW PowerShell window so OPSCOMPASS_TEST_CONNECTION is visible to 'dotnet test'."
