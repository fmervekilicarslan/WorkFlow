[CmdletBinding()]
param(
    [ValidateSet('Install','Run','Demo','Resume')][string]$Mode = 'Run',
    [ValidateRange(1024,65535)][int]$DatabasePort = 5433,
    [ValidateRange(1024,65535)][int]$HttpsPort = 5503
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$root = Join-Path $PSScriptRoot '.local-checkpoints'
$statePath = Join-Path $root 'portable.clixml'
$toolDir = Join-Path $root 'tools'
$project = 'WorkFlow.Mvc.csproj'

function Invoke-Checked([string]$Program, [string[]]$Arguments) {
    & $Program @Arguments
    if ($LASTEXITCODE -ne 0) { throw "$Program failed ($LASTEXITCODE)." }
}

function Wait-Database([string]$Container) {
    for ($attempt = 0; $attempt -lt 60; $attempt++) {
        docker exec $Container pg_isready -h 127.0.0.1 -U workflow_user -d workflow_db *> $null
        if ($LASTEXITCODE -eq 0) { return }
        Start-Sleep -Seconds 1
    }
    throw 'PostgreSQL did not become ready.'
}

if (-not (Get-Command dotnet.exe -ErrorAction SilentlyContinue)) {
    $env:Path = "$env:USERPROFILE\.dotnet;$env:Path"
}
Get-Command dotnet.exe, docker.exe -ErrorAction Stop | Out-Null
Invoke-Checked docker @('info','--format','{{.ServerVersion}}')
if ($Mode -eq 'Install') {
    if (Test-Path -LiteralPath $statePath) { throw 'Already installed. Use Run or Resume.' }
    if ($DatabasePort -eq $HttpsPort) { throw 'Choose distinct HTTPS and database ports.' }
    $ports = [Net.NetworkInformation.IPGlobalProperties]::GetIPGlobalProperties().GetActiveTcpListeners().Port
    if ($DatabasePort -in $ports -or $HttpsPort -in $ports) { throw 'Choose unused database and HTTPS ports.' }
    New-Item -ItemType Directory -Force -Path $root | Out-Null
    Invoke-Checked dotnet @('restore',$project)
    Invoke-Checked dotnet @('build',$project,'-c','Release','--no-restore')
    Invoke-Checked dotnet @('dev-certs','https','--trust')
    if (-not (Test-Path (Join-Path $toolDir 'dotnet-ef.exe'))) {
        Invoke-Checked dotnet @('tool','install','dotnet-ef','--tool-path',$toolDir,'--version','10.0.16')
    }
    $name = 'workflow-local-' + [guid]::NewGuid().ToString('N')
    $password = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $previousPassword = $env:POSTGRES_PASSWORD
    $env:POSTGRES_PASSWORD = $password
    try {
        $container = Invoke-Checked docker @('run','-d','--name',$name,'--env','POSTGRES_PASSWORD',
            '--env','POSTGRES_USER=workflow_user','--env','POSTGRES_DB=workflow_db',
            '--publish',"127.0.0.1:${DatabasePort}:5432",
            '--mount',"source=$name,target=/var/lib/postgresql/data",'postgres:17')
    } finally {
        $env:POSTGRES_PASSWORD = $previousPassword
    }
    $connection = "Host=127.0.0.1;Port=$DatabasePort;Database=workflow_db;Username=workflow_user;Password=$password"
    $state = [pscustomobject]@{
        Container = $container
        Port = $DatabasePort
        Connection = ConvertTo-SecureString $connection -AsPlainText -Force
    }
    $state | Export-Clixml -LiteralPath $statePath
} else {
    if (-not (Test-Path -LiteralPath $statePath)) { throw 'Run Install first.' }
    $state = Import-Clixml -LiteralPath $statePath
    if ($state.Container -notmatch '^[a-f0-9]{64}$') { throw 'Invalid local container ID.' }
    if ((Invoke-Checked docker @('inspect','--format','{{.State.Running}}',$state.Container)) -ne 'true') {
        Invoke-Checked docker @('start',$state.Container)
    }
}

if ((Invoke-Checked docker @('port',$state.Container,'5432/tcp')) -ne "127.0.0.1:$($state.Port)") {
    throw 'Unexpected database endpoint.'
}
Wait-Database $state.Container
$previousConnection = $env:ConnectionStrings__WorkFlowDb
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:DOTNET_ENVIRONMENT = 'Development'
$env:ConnectionStrings__WorkFlowDb = [Net.NetworkCredential]::new('', $state.Connection).Password
$env:Email__PublicOrigin = "https://localhost:$HttpsPort"
$env:Email__From = 'workflow@example.invalid'
$env:Email__PickupDirectory = Join-Path $root 'mail'
New-Item -ItemType Directory -Force -Path $env:Email__PickupDirectory | Out-Null
try {
    if ($Mode -in 'Install','Resume') {
        if ($Mode -eq 'Resume') {
            $tables = Invoke-Checked docker @('exec',$state.Container,'psql','-X','-U','workflow_user','-d','workflow_db','-At','-c',"SELECT count(*) FROM pg_tables WHERE schemaname='public'")
            if ($tables -ne '0') { throw 'Database is not empty. Check migrations before continuing.' }
        }
        Invoke-Checked (Join-Path $toolDir 'dotnet-ef.exe') @('database','update','--project',$project,'--configuration','Release','--no-build')
    }
    if ($Mode -eq 'Demo') {
        if ($state.Port -ne 5433) { throw 'The sample generator requires database port 5433.' }
        & ./Run-TeamSample.ps1 -Mode Seed
    } else {
        Invoke-Checked dotnet @('run','--project',$project,'-c','Release','--no-build','--no-launch-profile','--urls',$env:Email__PublicOrigin)
    }
} finally {
    $env:ConnectionStrings__WorkFlowDb = $previousConnection
}
