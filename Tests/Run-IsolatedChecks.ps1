# Windows / Docker Desktop runner. No User Secrets, live writes or automatic database deletion.
[CmdletBinding()]
param([switch]$ExistingOnly, [switch]$CalendarFocused, [switch]$CollaborationFocused, [switch]$WorkspaceFocused, [switch]$TeamNotificationsFocused, [switch]$FeaturesFocused, [switch]$ApplyAuthorizedTestMigrations)
$ErrorActionPreference = 'Stop'
if ($CalendarFocused -and -not $ExistingOnly) { throw 'Focused checks require ExistingOnly; provisioning is forbidden.' }
if ($CollaborationFocused -and -not $ExistingOnly) { throw 'Focused collaboration checks require ExistingOnly; provisioning is forbidden.' }
$focusedCount = @($CalendarFocused, $CollaborationFocused, $WorkspaceFocused, $TeamNotificationsFocused, $FeaturesFocused).Where({ $_.IsPresent }).Count
if ($focusedCount -gt 1) { throw 'Choose one focused test mode.' }
if ($FeaturesFocused -and -not $ExistingOnly) { throw 'Focused feature checks require ExistingOnly.' }
if ($WorkspaceFocused -and -not $ExistingOnly) { throw 'Focused workspace checks require ExistingOnly.' }
if ($TeamNotificationsFocused -and (-not $ExistingOnly -or $ApplyAuthorizedTestMigrations)) { throw 'Focused team notification checks require ExistingOnly and never apply migrations.' }
if ($ApplyAuthorizedTestMigrations -and (-not $ExistingOnly -or $CalendarFocused)) { throw 'Explicit test migration requires ExistingOnly and cannot use focused calendar mode.' }
Set-StrictMode -Version Latest
$projectRoot = Split-Path -Parent $PSScriptRoot
Set-Location -LiteralPath $projectRoot
$statePath = Join-Path $projectRoot '.local-checkpoints/isolated-tests.clixml'
if ($ExistingOnly -and -not (Test-Path -LiteralPath $statePath)) { throw 'Existing isolated test configuration required; refusing to create resources.' }
$testDll = Join-Path $projectRoot 'Tests/WorkFlow.Stage1Checks/bin/Release/net10.0/WorkFlow.Stage1Checks.dll'
if (-not (Test-Path -LiteralPath $testDll)) { throw 'Build Release tests before provisioning.' }
$portMapping = & docker port workflow-postgres 5432/tcp
if ($LASTEXITCODE -ne 0 -or $portMapping -ne '127.0.0.1:5433') { throw 'Unexpected PostgreSQL endpoint; refusing to provision.' }

function Invoke-AdminSql([string]$Database, [string]$Sql) {
    $previousErrorAction = $ErrorActionPreference
    try {
        $ErrorActionPreference = 'Continue'
        $sqlOutput = @($Sql | & docker exec -i workflow-postgres psql -U workflow_user -d $Database -X -q -A -t -v ON_ERROR_STOP=1 2>&1)
        $sqlExitCode = $LASTEXITCODE
    } finally { $ErrorActionPreference = $previousErrorAction }
    if ($sqlExitCode -ne 0) { throw 'PostgreSQL administration check failed; SQL details suppressed.' }
    return ($sqlOutput -join "`n").Trim()
}

function Get-LiveFingerprint {
    Invoke-AdminSql 'workflow_db' @'
BEGIN READ ONLY;
SELECT md5(jsonb_build_object(
 'tasks', (SELECT jsonb_agg(to_jsonb(t) ORDER BY "Id") FROM "Tasks" t),
 'projects', (SELECT jsonb_agg(to_jsonb(p) ORDER BY "Id") FROM "Projects" p),
 'members', (SELECT jsonb_agg(to_jsonb(m) ORDER BY "ProjectId", "UserId") FROM "ProjectMembers" m),
 'invitations', (SELECT jsonb_agg(to_jsonb(i) ORDER BY "Id") FROM "ProjectInvitations" i),
 'users', (SELECT jsonb_agg(to_jsonb(u) ORDER BY "Id") FROM "AspNetUsers" u),
 'comments', (SELECT jsonb_agg(to_jsonb(c) ORDER BY "Id") FROM "TaskComments" c),
 'activities', (SELECT jsonb_agg(to_jsonb(a) ORDER BY "Id") FROM "TaskActivities" a),
 'attachments', (SELECT jsonb_agg(to_jsonb(a) ORDER BY "Id") FROM "TaskAttachments" a),
 'followers', (SELECT jsonb_agg(to_jsonb(f) ORDER BY "TaskId", "UserId") FROM "TaskFollowers" f),
 'notifications', (SELECT jsonb_agg(to_jsonb(n) ORDER BY "Id") FROM "TaskNotifications" n),
 'user_tokens', (SELECT jsonb_agg(to_jsonb(t) ORDER BY "UserId", "LoginProvider", "Name") FROM "AspNetUserTokens" t),
 'migrations', (SELECT jsonb_agg(to_jsonb(m) ORDER BY "MigrationId") FROM "__EFMigrationsHistory" m),
 'sequence', (SELECT jsonb_build_object('last_value', last_value, 'is_called', is_called, 'log_cnt', log_cnt) FROM "TaskCodeSequence"),
 'database', (SELECT jsonb_build_object('owner', datdba, 'acl', datacl) FROM pg_database WHERE datname = current_database()),
 'schema_acl', (SELECT jsonb_agg(jsonb_build_object('name', nspname, 'owner', nspowner, 'acl', nspacl) ORDER BY nspname) FROM pg_namespace WHERE nspname = 'public'),
 'table_acl', (SELECT jsonb_agg(jsonb_build_object('name', relname, 'owner', relowner, 'acl', relacl) ORDER BY relname) FROM pg_class WHERE relnamespace = 'public'::regnamespace)
)::text);
COMMIT;
'@
}

$before = Get-LiveFingerprint
if ($before -notmatch '^[a-f0-9]{32}$') { throw 'Cannot establish live read-only baseline.' }
$originalConnection = [Environment]::GetEnvironmentVariable('WORKFLOW_TEST_CONNECTION', 'Process')
try {
    if (Test-Path -LiteralPath $statePath) {
        $state = Import-Clixml -LiteralPath $statePath
        $connectionValue = [System.Net.NetworkCredential]::new('', $state.Connection).Password
        $testName = $state.Name
    } else {
        $testName = 'workflow_test_' + [Guid]::NewGuid().ToString('N')
        $randomBytes = New-Object byte[] 32
        $rng = [System.Security.Cryptography.RandomNumberGenerator]::Create()
        try { $rng.GetBytes($randomBytes) } finally { $rng.Dispose() }
        $testPassword = [Convert]::ToBase64String($randomBytes)
        $connectionValue = "Host=127.0.0.1;Port=5433;Database=$testName;Username=$testName;Password=$testPassword"
        $admin = Invoke-AdminSql 'postgres' 'SELECT rolsuper AND rolcreaterole AND rolcreatedb FROM pg_roles WHERE rolname = current_user;'
        if ($admin -ne 't') { throw 'Existing administrator cannot provision safely; no privileges will be expanded.' }
        $null = Invoke-AdminSql 'postgres' "CREATE ROLE $testName LOGIN PASSWORD '$testPassword' NOSUPERUSER NOCREATEDB NOCREATEROLE NOINHERIT NOREPLICATION NOBYPASSRLS;"
        New-Item -ItemType Directory -Path (Split-Path -Parent $statePath) -Force | Out-Null
        [pscustomobject]@{ Name = $testName; Connection = (ConvertTo-SecureString $connectionValue -AsPlainText -Force) } | Export-Clixml -LiteralPath $statePath
        $null = Invoke-AdminSql 'postgres' "CREATE DATABASE $testName OWNER $testName TEMPLATE template0;"
        $null = Invoke-AdminSql 'postgres' "REVOKE ALL ON DATABASE $testName FROM PUBLIC;"
        Write-Output 'PASS: Unique test database and non-administrative role created; encrypted credentials kept only in ignored local checkpoint.'
    }
    if ($testName -notmatch '^workflow_test_[a-f0-9]{32}$') { throw 'Invalid stored test identity.' }
    $liveAccess = Invoke-AdminSql 'workflow_db' @"
BEGIN READ ONLY;
SELECT NOT has_database_privilege('$testName', current_database(), 'CREATE')
 AND NOT has_schema_privilege('$testName', 'public', 'CREATE')
 AND NOT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace
  AND CASE WHEN relkind IN ('r','p','v','m','f') THEN has_table_privilege('$testName', oid, 'SELECT,INSERT,UPDATE,DELETE,TRUNCATE,REFERENCES,TRIGGER') ELSE false END)
 AND NOT EXISTS (SELECT 1 FROM pg_class WHERE relnamespace = 'public'::regnamespace
  AND CASE WHEN relkind = 'S' THEN has_sequence_privilege('$testName', oid, 'USAGE,SELECT,UPDATE') ELSE false END);
COMMIT;
"@
    if ($liveAccess -ne 't') { throw 'Test role has access to live objects; stopping without modifying live permissions.' }
    Write-Output 'PASS: Test role has no live table, sequence or schema/database creation privileges.'
    [Environment]::SetEnvironmentVariable('WORKFLOW_TEST_CONNECTION', $connectionValue, 'Process')
    $modes = @()
    if ($ApplyAuthorizedTestMigrations -or -not $ExistingOnly) { $modes += '--prepare-test-database' }
    $modes += @(if ($FeaturesFocused) { '--features-focused' }
        elseif ($TeamNotificationsFocused) { '--team-notifications-focused' }
        elseif ($WorkspaceFocused) { '--workspace-focused' }
        elseif ($CollaborationFocused) { '--collaboration-focused' }
        elseif ($CalendarFocused) { '--calendar-focused' }
        else { '--database'; '--stage2' })
    foreach ($mode in $modes) {
        & dotnet $testDll $mode
        if ($LASTEXITCODE -ne 0) { throw "Isolated test mode failed: $mode" }
    }
} finally {
    [Environment]::SetEnvironmentVariable('WORKFLOW_TEST_CONNECTION', $originalConnection, 'Process')
    $after = Get-LiveFingerprint
    if ($after -ne $before) { throw 'Live baseline changed during the run; investigate concurrent activity.' }
    Write-Output 'PASS: Live tasks, migration history, sequence, owners and permissions unchanged.'
    Write-Output 'Test database and dedicated role retained. Removal requires separate approval.'
}
