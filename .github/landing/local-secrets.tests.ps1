# Запускать в чистой сессии PowerShell на Windows. Реальные файлы стенда не используются.
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:POSTGRES_OWNER_FILE -or $env:POSTGRES_APP_FILE) { throw 'Нужна чистая сессия' }
. "$PSScriptRoot/local-secrets.ps1"
$dir = [IO.Directory]::CreateTempSubdirectory('local219-').FullName
$project = Join-Path $dir 'project'
$root = Join-Path $dir 'store'
[void][IO.Directory]::CreateDirectory($project)
$source = Join-Path $project '.env.local'
$a = [guid]::NewGuid().ToString('N')
$b = [guid]::NewGuid().ToString('N')
$c = [guid]::NewGuid().ToString('N')
$fourth = [guid]::NewGuid().ToString('N')
function Write-TestPair($x,$y) {
    [IO.File]::WriteAllText($source,"POSTGRES_OWNER_PASSWORD=$x`nPOSTGRES_APP_PASSWORD=$y")
}
function Assert-LocalRefusal([string]$Action='Use') {
    try { Initialize-LandingSecrets $project $root $Action } catch {
        if ($_.Exception.Message -cnotlike 'Секреты PostgreSQL*' -or $_.Exception.Message -match "$a|$b|$c|$fourth") {
            throw 'Ошибка маскирования'
        }
        return
    }
    throw 'Ожидался отказ'
}
try {
    Assert-LocalRefusal
    Write-TestPair $a ''
    Assert-LocalRefusal
    Write-TestPair $a $a
    Assert-LocalRefusal
    Write-TestPair $a $b
    [IO.File]::AppendAllText($source,"`nPOSTGRES_APP_PASSWORD=$c")
    Assert-LocalRefusal
    Write-TestPair $a $b
    [IO.File]::AppendAllText($source,"`nPOSTGRES_PORT=12345")
    Assert-LocalRefusal
    Write-TestPair $a $b
    Initialize-LandingSecrets $project $root
    $old = $env:POSTGRES_OWNER_FILE
    $app = $env:POSTGRES_APP_FILE
    Initialize-LandingSecrets $project $root
    if ($old -cne $env:POSTGRES_OWNER_FILE -or $app -cne $env:POSTGRES_APP_FILE) { throw 'Сменились пути' }
    $env:POSTGRES_APP_FILE = $old
    Assert-LocalRefusal
    $env:POSTGRES_APP_FILE = $app
    $lock = $null
    Initialize-LandingSecrets $project $root -Lease ([ref]$lock)
    try { Assert-LocalRefusal } finally { $lock.Dispose() }
    Write-TestPair $c $b
    Assert-LocalRefusal
    Assert-LocalRefusal Stage
    Write-TestPair $b $a
    Assert-LocalRefusal Stage
    Write-TestPair $c $fourth
    Initialize-LandingSecrets $project $root Stage
    Write-TestPair $fourth $c
    Assert-LocalRefusal Stage
    Write-TestPair $a $b
    Assert-LocalRefusal
    Initialize-LandingSecrets $project $root CancelStage
    Write-TestPair $c $fourth
    Initialize-LandingSecrets $project $root Stage
    if ($old -cne $env:POSTGRES_OWNER_FILE) { throw 'Преждевременное переключение' }
    Assert-LocalRefusal
    Initialize-LandingSecrets $project $root Activate
    if ($old -ceq $env:POSTGRES_OWNER_FILE -or [IO.File]::ReadAllText($env:POSTGRES_OWNER_FILE) -cne $c) {
        throw 'Версия не сменилась'
    }
    Write-TestPair $a $b
    Initialize-LandingSecrets $project $root Rollback
    if ($old -cne $env:POSTGRES_OWNER_FILE) { throw 'Ошибка отката' }
    $acl = Get-Acl -LiteralPath $old
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
        [Security.Principal.SecurityIdentifier]::new('S-1-5-18'),'Read','Allow'))
    Set-Acl -LiteralPath $old -AclObject $acl
    Assert-LocalRefusal
    'Проверки локальных секретов пройдены'
} finally {
    $env:POSTGRES_OWNER_FILE = $null
    $env:POSTGRES_APP_FILE = $null
    if ((Resolve-Path -LiteralPath $dir).Path -eq $dir -and
        [IO.Directory]::GetParent($dir).FullName -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
        (Split-Path $dir -Leaf) -match '^local219-[a-z0-9.]+$' -and !(Get-Item -LiteralPath $dir).LinkType) {
        Remove-Item -LiteralPath $dir -Force -Recurse
    }
}
