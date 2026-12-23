# Read-only guard for #229. No command in this script modifies a cluster or database.
# Run with psql -XAt -v ON_ERROR_STOP=1 as the owner from the deployment projection.
# Supply ExpectedOwner independently from that projection, never from this query.
function Get-ResearchTargetQuery {
    @'
SELECT json_build_object(
    'Database', current_database(),
    'ClusterOwner', bootstrap.rolname,
    'ClusterLogin', bootstrap.rolcanlogin,
    'DatabaseOwner', dbowner.rolname,
    'OwnerLogin', dbowner.rolcanlogin,
    'OwnerSuperuser', dbowner.rolsuper,
    'SessionUser', session_user,
    'PostgresMajor', current_setting('server_version_num')::int / 10000,
    'Connections', (SELECT count(*) FROM pg_stat_activity
        WHERE datid = d.oid AND pid <> pg_backend_pid()),
    'History', (SELECT string_agg("MigrationId", ',' ORDER BY "MigrationId")
        FROM public."__EFMigrationsHistory"))
FROM pg_database d
JOIN pg_roles dbowner ON dbowner.oid = d.datdba
JOIN pg_roles bootstrap ON bootstrap.oid = 10
WHERE d.datname = current_database();
'@
}

function Assert-ResearchTarget {
    param([Parameter(Mandatory)]$Target)
    foreach ($key in 'Containers','Connections','RunningPeers','PostgresMajor') {
        if ($Target.$key -isnot [int] -and $Target.$key -isnot [long]) { throw "Missing or invalid count ($key)" }
    }
    foreach ($key in 'Context','Endpoint','Project','Service','Volume','Database','History',
        'ClusterOwner','DatabaseOwner','ExpectedOwner','SessionUser') {
        if ($Target.$key -isnot [string] -or [string]::IsNullOrWhiteSpace($Target.$key)) {
            throw "Missing or ambiguous identity ($key)"
        }
    }
    foreach ($key in 'ClusterLogin','OwnerLogin','OwnerSuperuser') {
        if ($Target.$key -isnot [bool]) { throw "Missing or invalid role attribute ($key)" }
    }
    if (!$Target.Context.Equals('desktop-linux', [StringComparison]::Ordinal) -or
        !$Target.Endpoint.Equals('npipe:////./pipe/dockerDesktopLinuxEngine', [StringComparison]::Ordinal) -or
        !$Target.Project.Equals('research195', [StringComparison]::Ordinal) -or !$Target.Service.Equals('db', [StringComparison]::Ordinal) -or
        !$Target.Volume.Equals('research195_pgdata', [StringComparison]::Ordinal) -or !$Target.Database.Equals('research', [StringComparison]::Ordinal) -or
        $Target.Containers -ne 1 -or $Target.Connections -ne 0 -or
        $Target.RunningPeers -ne 0 -or $Target.PostgresMajor -ne 16 -or
        !$Target.ClusterOwner.Equals('postgres', [StringComparison]::Ordinal) -or $Target.ClusterLogin -or
        !$Target.OwnerLogin -or !$Target.OwnerSuperuser -or
        $Target.DatabaseOwner -ceq $Target.ClusterOwner -or
        !$Target.DatabaseOwner.Equals($Target.ExpectedOwner, [StringComparison]::Ordinal) -or !$Target.SessionUser.Equals($Target.ExpectedOwner, [StringComparison]::Ordinal) -or
        !$Target.History.Equals('20261221152930_Init,20261221211221_SharedCandles,20261222134545_NewsArchive,20261222190000_NewsDirectory', [StringComparison]::Ordinal)) {
        throw 'Несовпадение цели, версии или состояния проекта. Переход запрещён.'
    }
}

function Test-ResearchTarget {
    $fixture = @{
        Context='desktop-linux'
        Endpoint='npipe:////./pipe/dockerDesktopLinuxEngine'
        Project='research195'
        Service='db'
        Volume='research195_pgdata'
        Database='research'
        Containers=1
        Connections=0
        RunningPeers=0
        PostgresMajor=16
        ClusterOwner='postgres'
        ClusterLogin=$false
        OwnerLogin=$true
        OwnerSuperuser=$true
        ExpectedOwner='example'
        SessionUser='example'
        DatabaseOwner='example'
        History='20261221152930_Init,20261221211221_SharedCandles,20261222134545_NewsArchive,20261222190000_NewsDirectory'
    }
    Assert-ResearchTarget $fixture
    foreach ($key in $fixture.Keys) {
        $other = $fixture.Clone()
        $other[$key] = if ($fixture[$key] -is [int]) { 2 }
            elseif ($fixture[$key] -is [bool]) { !$fixture[$key] }
            else { 'other' }
        $refused = $false
        try { Assert-ResearchTarget $other } catch { $refused = $true }
        if (!$refused) { throw "Accepted an invalid target ($key)" }
    }
}
