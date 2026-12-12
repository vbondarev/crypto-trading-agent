param(
    [Parameter(Mandatory)][ValidatePattern('^[0-9a-f]{40}$')] [string]$Head,
    [string]$Archive,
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
$phase = 'image'
try {
    Get-Content -Raw "$PSScriptRoot/Dockerfile" | docker build -q -t $image - > $null
    docker volume create $work > $null
    docker volume create $reports > $null
    # Only the tar stream crosses into the build. Never check out the candidate on the runner.
    $phase = 'source'
    git archive --format=tar $Head | docker run @offline -i -v "$work`:/work" $image tar --no-same-owner -xf - *> $null
    $phase = 'restore'
    docker run @common -v "$work`:/work" $image dotnet restore Simulator.slnx *> $null
    $phase = 'build'
    docker run @offline -v "$work`:/work" $image dotnet build Simulator.slnx -c Release --no-restore *> $null
    $phase = 'assembly'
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
        $phase = 'integrity'
        if ((Get-FileHash -LiteralPath $Archive).Hash -ne '8a2046f9fee460bd358ef98f5b6947d50813cb959cda7d112ebd2e7345e3eb04') { throw 'Invalid package' }
        $phase = 'strict'
        docker run @test -v "$Archive`:/archive.tar.xz:ro" $image dotnet $dll --references check /archive.tar.xz $out *> $null
    } else {
        $phase = 'ordinary'
        docker run @test $image dotnet test --solution Simulator.slnx -c Release --no-build --no-restore -- --report-xunit-xml --results-directory $out --report-xunit-xml-filename ordinary.xml *> $null
    }
    $phase = 'evidence'
    $mode = if ($Archive) { 'archive' } else { 'ordinary' }
    docker run @offline --read-only --tmpfs /tmp -e HOME=/tmp -v "$work`:/work:ro" -v "$reports`:/evidence:ro" -v "$PSScriptRoot`:/ci:ro" -w /ci $image pwsh -NoProfile -File /ci/verify.ps1 $mode $out $dll $hash $start *> $null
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
