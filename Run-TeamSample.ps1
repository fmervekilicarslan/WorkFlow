[CmdletBinding()]
param(
    [ValidateSet('Seed', 'Status', 'Cleanup', 'CopyPassword')][string]$Mode = 'Status',
    [ValidateSet('deniz', 'elif', 'mert', 'selin', 'arda')][string]$Account
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$sampleRoot = Join-Path $PSScriptRoot '.local-checkpoints/team-sample'
$vaultPath = Join-Path $sampleRoot 'credentials.clixml'
$aliases = @('deniz', 'elif', 'mert', 'selin', 'arda')

if ($Mode -eq 'CopyPassword') {
    if (-not $Account -or -not (Test-Path -LiteralPath $vaultPath)) {
        throw 'Choose an example account and use the Windows account that created the local login vault.'
    }
    $vault = Import-Clixml -LiteralPath $vaultPath
    $login = $vault[$Account]
    if ($login -isnot [Management.Automation.PSCredential]) { throw 'Example credential is missing.' }
    Set-Clipboard -Value $login.GetNetworkCredential().Password
    Write-Output "Password copied to the Windows clipboard for $($login.UserName)."
    return
}

$dll = Join-Path $PSScriptRoot 'bin/Release/net10.0/WorkFlow.Mvc.dll'
if (-not (Test-Path -LiteralPath $dll)) { throw 'Build WorkFlow.Mvc in Release before running the example workspace command.' }
$loginData = $null
if ($Mode -eq 'Seed') {
    if (-not (Test-Path -LiteralPath $vaultPath)) {
        if (Test-Path -LiteralPath (Join-Path $sampleRoot 'state.json')) {
            throw 'The existing local password vault is needed to resume this workspace.'
        }
        if (-not (Test-Path -LiteralPath $sampleRoot)) {
            New-Item -ItemType Directory -Path $sampleRoot | Out-Null
        }
        $vault = @{}
        $random = [Security.Cryptography.RandomNumberGenerator]::Create()
        try {
            foreach ($alias in $aliases) {
                $entropy = New-Object byte[] 32
                $random.GetBytes($entropy)
                $randomPassphrase = 'Aa9!' + [Convert]::ToBase64String($entropy)
                $protected = ConvertTo-SecureString -String $randomPassphrase -AsPlainText -Force
                $vault[$alias] = [Management.Automation.PSCredential]::new("$alias@workflow.example.invalid", $protected)
            }
        } finally { $random.Dispose() }
        $temporaryVault = $vaultPath + '.' + [Guid]::NewGuid().ToString('N')
        $vault | Export-Clixml -LiteralPath $temporaryVault
        [IO.File]::Move($temporaryVault, $vaultPath)
    }
    $vault = Import-Clixml -LiteralPath $vaultPath
    $loginData = @{}
    foreach ($alias in $aliases) {
        $login = $vault[$alias]
        if ($login -isnot [Management.Automation.PSCredential]) { throw 'The local example credential does not match the expected account list.' }
        $loginData[$alias] = $login.GetNetworkCredential().Password
    }
}

$start = New-Object Diagnostics.ProcessStartInfo
$start.FileName = (Get-Command dotnet.exe).Source
$start.Arguments = '"' + $dll + '" --team-sample ' + $Mode.ToLowerInvariant()
$start.WorkingDirectory = $PSScriptRoot
$start.UseShellExecute = $false
$start.CreateNoWindow = $true
$start.RedirectStandardInput = $Mode -eq 'Seed'
$start.RedirectStandardOutput = $true
$start.RedirectStandardError = $true
$start.StandardOutputEncoding = [Text.Encoding]::UTF8
$start.StandardErrorEncoding = [Text.Encoding]::UTF8
$start.EnvironmentVariables['ASPNETCORE_ENVIRONMENT'] = 'Development'
$start.EnvironmentVariables['DOTNET_ENVIRONMENT'] = 'Development'
$start.EnvironmentVariables['DOTNET_ROOT'] = Split-Path -Parent $start.FileName
$process = [Diagnostics.Process]::Start($start)
try {
    $output = $process.StandardOutput.ReadToEndAsync()
    $diagnostics = $process.StandardError.ReadToEndAsync()
    if ($Mode -eq 'Seed') {
        try { $process.StandardInput.Write(($loginData | ConvertTo-Json -Compress)) }
        finally { $process.StandardInput.Close(); $loginData.Clear() }
    }
    $process.WaitForExit()
    $report = $output.GetAwaiter().GetResult().Trim()
    $failure = $diagnostics.GetAwaiter().GetResult().Trim()
    if ($report) { Write-Output $report }
    if ($failure) { Write-Warning $failure }
    if ($process.ExitCode -ne 0) { throw 'Example workspace command failed. Its safe diagnostic appears above.' }
} finally { $process.Dispose() }
