param([Parameter(Mandatory)][string]$Revision)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/gate.ps1"
function Get-Evidence($Path) {
    $json = gh api "repos/vbondarev/crypto-trading-agent/$Path"
    if ($LASTEXITCODE) { throw 'Evidence unavailable' }
    $json | ConvertFrom-Json
}
if ($Revision -cnotmatch '^[a-f0-9]{40}$' -or $env:GITHUB_REF -ne 'refs/heads/main') { throw 'Expected main SHA' }
$commit = Get-Evidence "commits/$Revision"
$base = $commit.parents[0].sha
$prs = @(Get-Evidence "commits/$Revision/pulls?per_page=100" | Where-Object merge_commit_sha -eq $Revision)
if ($prs.Count -ne 1) { throw 'Ambiguous pull request' }
$pr = Get-Evidence "pulls/$($prs[0].number)"
$head = $pr.head.sha
$tree = (Get-Evidence "git/commits/$head").tree.sha
$statuses = Get-Evidence "commits/$head/statuses?per_page=100"
$url = ($statuses | Where-Object context -eq 'dotnet-tests' | Select-Object -First 1).target_url
if ($url -notmatch '/actions/runs/(\d+)$') { throw 'No controller run' }
$controller = Get-Evidence "actions/runs/$($Matches[1])"
$checks = (Get-Evidence "commits/$head/check-runs?check_name=landing-image&filter=latest").check_runs
if ($checks.Count -ne 1) { throw 'Ambiguous Landing check' }
$check = $checks[0]
if ($check.details_url -notmatch '/actions/runs/(\d+)/job/(\d+)') { throw 'Missing Actions source' }
$runId = $Matches[1]
$job = Get-Evidence "actions/jobs/$($Matches[2])"
$run = Get-Evidence "actions/runs/$runId"
Assert-LandingEvidence $commit $pr $tree $base $statuses $controller $run $job $check
Write-Host "Verified PR $($pr.number) HEAD $head BASE $base tree $tree release $Revision"
