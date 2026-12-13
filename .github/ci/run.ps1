param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')] [string]$Head,
    [string]$Archive,
    [ValidateSet('project','solution')][string]$Target = 'project',
    [string]$Metrics,
    [switch]$CompareLocal,
    [ValidateSet('probe','error','cancel')] [string]$Probe,
    [ValidatePattern('^[0-9]+$')] [string]$RunId
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
if ($PSVersionTable.PSVersion -lt [version]'7.4') { throw 'Binary pipes require PowerShell 7.4+' }
$id = 'ci-' + [guid]::NewGuid().ToString('N')
$image = "simulator:$id"
$dll = '/work/src/tests/Simulator.Core.Tests/bin/Release/net11.0/Simulator.Core.Tests.dll'
$out = "/evidence/$id"
$work = "$id-work"
$reports = "$id-reports"
$common = @('--rm','--cap-drop=ALL','--security-opt=no-new-privileges','--pids-limit=1024','--log-driver=none')
$offline = $common + @('--network=none')
$project = 'tests/Simulator.Core.Tests/Simulator.Core.Tests.csproj'
$entry = if ($Target -eq 'solution') { 'Simulator.slnx' } else { $project }
$testArgs = if ($Target -eq 'solution') { '--solution', $entry } else { '--project', $entry }
$times = @{}
$timer = [Diagnostics.Stopwatch]::StartNew()
function Complete-Phase {
    $times[$phase] = $timer.ElapsedMilliseconds
    $timer.Restart()
}
$phase = 'image'
try {
    Get-Content -Raw "$PSScriptRoot/Dockerfile" | docker build -q -t $image - > $null
    docker volume create $work > $null
    docker volume create $reports > $null
    # Only the tar stream crosses into the build. Never check out the candidate on the runner.
    Complete-Phase
    $phase = 'source'
    git archive --format=tar $Head | docker run @offline -i -v "$work`:/work" $image tar --no-same-owner -xf - *> $null
    Complete-Phase
    if (!$Archive) {
        $phase = 'inventory'
        $paths = [string[]]@(git ls-tree -r --name-only $Head | Where-Object { $_ -match '\.[^/]*proj$' })
        [Array]::Sort($paths, [StringComparer]::Ordinal)
        $inventory = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($paths -join "|"))))
        docker run @offline --read-only --tmpfs /tmp -e HOME=/tmp -v "$work`:/work:ro" -v "$PSScriptRoot`:/ci:ro" $image pwsh -NoProfile -File /ci/projects.ps1 /work/src $project $inventory *> $null
        Complete-Phase
    }
    $phase = 'restore'
    docker run @common -v "$work`:/work" $image dotnet restore $entry *> $null
    Complete-Phase
    $phase = 'build'
    docker run @offline -v "$work`:/work" $image dotnet build $entry -c Release --no-restore *> $null
    Complete-Phase
    $phase = 'assembly'
    docker run @offline -v "$work`:/work:ro" $image bash -ec '
        for p in Analytics Simulator.Core Simulator.WebApi; do test -f "src/$p/bin/Release/net11.0/$p.dll"; done
        web=src/Simulator.Web/bin/Release/net11.0/Simulator.Web.dll
        if [ "$1" = solution ]; then test -f "$web"; else test ! -e "$web" && test ! -e src/Simulator.Web/obj/project.assets.json; fi
    ' graph $Target *> $null
    $digest = docker run @offline -v "$work`:/work:ro" $image sha256sum -- $dll 2>$null
    if ($digest -cnotmatch '^([a-f0-9]{64})  /work/') { throw 'Invalid assembly' }
    $hash = $Matches[1]
    $start = docker run @offline $image date -u +%s
    $test = $offline + @('-v',"$work`:/work",'-v',"$reports`:/evidence")
    if ($IsLinux -and ($Probe -or $Archive)) {
        # A capability-free container cannot read a runner-owned 0600 bind mount.
        $runnerGroup = id -g
        if ($runnerGroup -cnotmatch '^[0-9]+$') { throw 'Invalid group' }
        $test += @('--group-add', $runnerGroup)
    }
    if ($Probe) {
        Complete-Phase
        $phase = 'probe'
        if ($Archive -or !$RunId) { throw 'Invalid probe' }
        # A non-sensitive canary follows the same read-only mount and output suppression path.
        $marker = [IO.Path]::GetTempFileName()
        $bytes = [Text.Encoding]::UTF8.GetBytes("simulator-probe-$RunId")
        Set-Content -LiteralPath $marker -Value ([Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($bytes)))
        if ($IsLinux) { [IO.File]::SetUnixFileMode($marker, [IO.UnixFileMode]'UserRead, GroupRead') }
        docker run @test -v "$marker`:/archive.tar.xz:ro" $image bash -ec 'cat /archive.tar.xz; cat /archive.tar.xz >&2; case "$1" in error) exit 7;; cancel) sleep 300; exit 8;; esac' probe $Probe *> $null
    }
    if ($Archive) {
        Complete-Phase
        $phase = 'integrity'
        if ((Get-FileHash -LiteralPath $Archive).Hash -ne '8a2046f9fee460bd358ef98f5b6947d50813cb959cda7d112ebd2e7345e3eb04') { throw 'Invalid package' }
        Complete-Phase
        $phase = 'strict'
        docker run @test -v "$Archive`:/archive.tar.xz:ro" $image dotnet $dll --references check /archive.tar.xz $out *> $null
    } else {
        Complete-Phase
        $phase = 'ordinary'
        docker run @test $image dotnet test @testArgs -c Release --no-build --no-restore -- --report-xunit-xml --results-directory $out --report-xunit-xml-filename ordinary.xml *> $null
    }
    Complete-Phase
    $phase = 'evidence'
    $mode = if ($Archive) { 'archive' } else { 'ordinary' }
    $proof = @()
    if ($CompareLocal) {
        if ($Archive -or $Probe -or $env:GITHUB_ACTIONS) { throw 'Local ordinary only' }
        $proof += '-Fingerprint'
    }
    $result = docker run @offline --read-only --tmpfs /tmp -e HOME=/tmp -v "$work`:/work:ro" -v "$reports`:/evidence:ro" -v "$PSScriptRoot`:/ci:ro" -w /ci $image pwsh -NoProfile -File /ci/verify.ps1 $mode $out $dll $hash $start @proof 2> $null
    if ($CompareLocal) {
        if ($result -isnot [string] -or $result -cnotmatch '^[0-9]+:[A-F0-9]{64}$') { throw 'Invalid result' }
        Write-Output $result
    }
    Complete-Phase
    if ($Metrics) { [IO.File]::WriteAllText($Metrics, ($times | ConvertTo-Json -Compress)) }
    Write-Output 'Verified'
} catch {
    # Only the trusted host writes this line. Never forward a process error to Actions.
    Write-Output "failed:$phase"
    throw "CI failed at $phase"
} finally {
    $PSNativeCommandUseErrorActionPreference = $false
    if ($marker) { Remove-Item -LiteralPath $marker -Force }
    docker volume rm $work $reports *> $null
    docker image rm $image *> $null
}
