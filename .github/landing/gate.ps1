# The push SHA may be a squash commit. Require identical content and the
# exact base the two protected status contexts were issued against.
function Assert-LandingEvidence($Commit, $Pr, $HeadTree, $Base, $Statuses, $Controller, $Run, $Job, $Check) {
    $head = $Pr.head.sha
    $repo = 'vbondarev/crypto-trading-agent'
    if ($Pr.base.repo.full_name -ne $repo -or $Pr.base.ref -ne 'main' -or !$Pr.merged -or
        $Pr.merge_commit_sha -ne $Commit.sha -or $Pr.base.sha -ne $Base -or
        $Commit.parents[0].sha -ne $Base -or $head -notmatch '^[a-f0-9]{40}$' -or
        !$HeadTree -or $HeadTree -ne $Commit.commit.tree.sha) { throw 'Unverified merge tree or parent' }

    foreach ($context in 'dotnet-tests','references/strict') {
        $latest = $Statuses | Where-Object context -eq $context | Select-Object -First 1
        if ($latest.state -ne 'success' -or $latest.creator.id -ne 368359774 -or
            $latest.target_url -ne "https://github.com/$repo/actions/runs/$($Controller.id)") {
            throw 'Missing or untrusted simulator status'
        }
    }
    $identity = "CI $($Pr.number) $($Pr.head.repo.id) $head $Base"
    if ($Controller.display_title -ne $identity -or $Controller.path -ne '.github/workflows/controller.yml' -or
        $Controller.conclusion -ne 'success' -or $Controller.repository.full_name -ne $repo) {
        throw 'Controller identity mismatch'
    }
    if ($Run.repository.full_name -ne $repo -or $Run.event -ne 'pull_request' -or
        $Run.path -ne '.github/workflows/landing.yml' -or $Run.head_sha -ne $head -or
        $Run.conclusion -ne 'success' -or $Run.display_title -ne "Landing $($Pr.number) $head $Base" -or
        $Job.name -ne 'landing-image' -or $Job.run_id -ne $Run.id -or $Job.conclusion -ne 'success' -or
        $Check.app.id -ne 15368 -or $Check.head_sha -ne $head -or $Check.name -ne 'landing-image' -or
        $Check.conclusion -ne 'success' -or $Check.id -ne $Job.id -or
        $Check.check_suite.id -ne $Run.check_suite_id) { throw 'Landing identity mismatch' }
    foreach ($step in 'Verify checkout','Build, audit and smoke test') {
        $matchesStep = @($Job.steps | Where-Object name -eq $step)
        if ($matchesStep.Count -ne 1 -or $matchesStep[0].conclusion -ne 'success') { throw 'Missing PR evidence' }
    }
}
