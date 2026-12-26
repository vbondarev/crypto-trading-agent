$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/gate.ps1"
. "$PSScriptRoot/policy.ps1" -SyntheticContext

function Assert-Rejection([scriptblock]$Action) {
    try { & $Action } catch { return }
    throw 'Expected a rejection'
}

if ($inputsForBuild -cmatch '^src/Simulator\.Migrator/Seed/|/appsettings\.json$|/bundle\.json$') {
    throw 'Test context includes production data'
}
# The coordinator references namespaces defined below its project root.
foreach ($path in 'src/Simulator.Coordinator/Program.cs',
    'src/Simulator.Coordinator/Configuration/CodexOptions.cs',
    'src/Simulator.Persistence/Simulator.Persistence.csproj',
    'src/Simulator.Persistence/Database/ResearchDb.cs',
    'src/Simulator.Persistence/Migrations/20261225190000_Init.cs',
    'src/Simulator.Hosting/Extensions/JournalExtensions.cs') {
    if ($path -cnotin $inputsForBuild) { throw "Missing build source: $path" }
}

$head = 'a' * 40
$base = 'b' * 40
$tree = 'c' * 40
$sha = 'd' * 40
$repo = @{ full_name = 'vbondarev/crypto-trading-agent'; id = 1 }
$commit = @{ sha=$sha; parents=@(@{sha=$base}); commit=@{tree=@{sha=$tree}} }
$pr = @{ number=1; merged=$true; merge_commit_sha=$sha
    head=@{sha=$head;repo=$repo}; base=@{sha=$base;repo=$repo;ref='main'} }
$statuses = foreach ($name in 'dotnet-tests','references/strict') {
    @{ context=$name; creator=@{id=368359774}; state='success'
       target_url="https://github.com/$($repo.full_name)/actions/runs/10" }
}
$controller = @{ id=10; display_title="CI 1 1 $head $base"; repository=$repo
    path='.github/workflows/controller.yml'; conclusion='success' }
$run = @{ repository=$repo; id=20; check_suite_id=30; event='pull_request'; head_sha=$head
    path='.github/workflows/landing.yml'; display_title="Landing 1 $head $base"; conclusion='success' }
$job = @{ id=40; run_id=20; name='landing-image'; conclusion='success'; steps=@(
    @{name='Verify checkout'; conclusion='success'}, @{name='Build, audit and smoke test'; conclusion='success'}
)}
$check = @{ id=40; check_suite=@{id=30}; app=@{id=15368}; name='landing-image'; conclusion='success'; head_sha=$head }
function Test-Evidence { Assert-LandingEvidence $commit $pr $tree $base $statuses $controller $run $job $check }
Test-Evidence
Assert-Rejection { $tree='mismatch'; Test-Evidence }
Assert-Rejection { $statuses=@(); Test-Evidence }
Assert-Rejection { $base=$head; Test-Evidence }
$statuses[1].state='pending'
Assert-Rejection { Test-Evidence }
$statuses[1].state='success'
$check.app.id=0
Assert-Rejection { Test-Evidence }
$check.app.id=15368
$job.steps[1].conclusion='skipped'
Assert-Rejection { Test-Evidence }
Assert-Rejection { Assert-PublicText 'LANDING_PRIVATE_SENTINEL' }
Write-Host 'Negative checks passed'
foreach ($message in 'ERROR: failed to configure gha cache importer','ERROR: cache service unavailable',
    'failed to solve: ACTIONS_RUNTIME_TOKEN expired','ERROR: cache export timed out') {
    if (!(Test-CacheFailure @($message))) { throw 'Cache recovery missing' }
}
if (Test-CacheFailure @('ERROR: cache unavailable','ERROR: process dotnet did not complete successfully')) {
    throw 'Build failure masked'
}
$summary = Get-BuildFailureSummary @(
    '#22 [login 4/6] RUN echo LANDING_PRIVATE_SENTINEL'
    '#22 ERROR: process failed with exit code: 1'
    'Codex.Dockerfile:9'
    'error NU1301 https://example.invalid/?access_token=secret'
    'unexpected status 403 Forbidden'
)
if ($summary -cne 'stage=login 4/6 diagnostics=HTTP=403,NU1301,exit=1,line=9') {
    throw 'Expected bounded BuildKit diagnostics'
}
if ((Get-BuildFailureSummary @('ERROR: LANDING_PRIVATE_SENTINEL')) -cne 'stage=unknown diagnostics=') {
    throw 'Unexpected BuildKit fallback'
}
# Второй набор проверок того же коммита не должен отменять новый успех
# или позволять старому успеху скрыть незавершённую либо проваленную повторную проверку.
$job.steps[1].conclusion='success'
$check.details_url='https://github.com/vbondarev/crypto-trading-agent/actions/runs/20/job/40'
$older = $check.Clone()
$older.id=39
$older.details_url='https://github.com/vbondarev/crypto-trading-agent/actions/runs/19/job/39'
$page = @{ total_count=2; check_runs=@($older,$check) }
$check = Select-LandingCheck $page $head
Test-Evidence
foreach ($state in 'failure','cancelled',$null) {
    $check.conclusion=$state
    $check = Select-LandingCheck $page $head
    Assert-Rejection { Test-Evidence }
}
$page.check_runs=@($check,$older)
$check.conclusion='success'
$check = Select-LandingCheck $page $head
Test-Evidence
$older.app=@{id=0}
Assert-Rejection { Select-LandingCheck $page $head }
$page.total_count=3
Assert-Rejection { Select-LandingCheck $page $head }
Write-Host 'Repeated suite tests passed'
