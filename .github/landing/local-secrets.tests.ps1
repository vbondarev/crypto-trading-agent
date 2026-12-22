# Windows, disposable files only. Never use the current checkout as the test input.
$ErrorActionPreference = 'Stop'
if (!$IsWindows -or $env:POSTGRES_OWNER_FILE -or $env:POSTGRES_APP_FILE -or $env:POSTGRES_WEB_FILE) { throw 'Нужна чистая сессия' }
. "$PSScriptRoot/local-secrets.ps1"
$base = [IO.Directory]::CreateTempSubdirectory('local231-').FullName
$project = Join-Path $base 'project'
$parent = Join-Path $project 'src'
[void][IO.Directory]::CreateDirectory($parent)
$hosting = Join-Path $parent 'Simulator.Hosting'
$root = Join-Path $base 'projections'
$source = Join-Path $hosting 'appsettings.secrets.json'
$sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
function Assert-LocalRefusal {
    $lease=$null
    try { Initialize-LandingSecrets $project $root ([ref]$lease) } catch {
        if ($_.Exception.Message -cne 'Подготовка локальных учётных данных отклонена [***]') { throw 'Ошибка маскирования' }
        return
    }
    Close-LandingSecrets $lease
    throw 'Ожидался отказ'
}
function Test-Isolation {
    $lease=$null
    Initialize-LandingSecrets $project $root ([ref]$lease)
    try {
        $web=Get-Content -Raw -LiteralPath $env:POSTGRES_WEB_FILE | ConvertFrom-Json
        $app=Get-Content -Raw -LiteralPath $env:POSTGRES_APP_FILE | ConvertFrom-Json
        $owner=Get-Content -Raw -LiteralPath $env:POSTGRES_OWNER_FILE | ConvertFrom-Json
        if ($web.Fred -cne $inputData.Fred -or $web.Bls -cne $inputData.Bls -or $owner.Password -cne $inputData.Migrations.Password -or
            $app.Password -cne $inputData.Application.Password -or $web.Password -cne $app.Password -or $app.Fred -or $owner.Bls) {
            throw 'Несоответствие роли'
        }
        return $lease.Directory
    } finally { Close-LandingSecrets $lease }
}
$passed = $false
try {
    New-ProtectedDirectory $hosting $sid
    Assert-LocalRefusal
    [IO.File]::WriteAllText($source,'{')
    Assert-LocalRefusal
    foreach ($invalid in '{"Application":"text"}','{"Application":{"Username":"synthetic","Password":123}}') {
        [IO.File]::WriteAllText($source,$invalid)
        Assert-LocalRefusal
    }
    $inputData = @{Application=@{Username='synthetic_app';Password='app-marker'};Migrations=@{Username='synthetic_owner';Password='owner-marker'};Fred='test-one'}
    [IO.File]::WriteAllText($source,($inputData | ConvertTo-Json))
    $first=Test-Isolation
    if (Test-Path $first) {throw 'Не очищено'}
    $inputData.Fred='test-two'
    [IO.File]::WriteAllText($source,($inputData | ConvertTo-Json))
    $second=Test-Isolation
    if ($first -eq $second -or (Test-Path $second)) { throw 'Повторное использование' }
    # A crash can leave a closed projection directory behind. Never consume its contents.
    $stale = Join-Path $root ('run-'+[guid]::NewGuid().ToString('N'))
    New-ProtectedDirectory $stale $sid
    [IO.File]::WriteAllText((Join-Path $stale 'web'),'stale')
    $null = Test-Isolation
    if (Test-Path $stale) { throw 'Сохранён старый комплект' }

    $link = Join-Path $hosting 'alias'
    [void](New-Item -ItemType HardLink -Path $link -Target $source)
    try { Assert-LocalRefusal } finally { [IO.File]::Delete($link) }

    $folderInfo = [IO.DirectoryInfo]::new($hosting)
    $original = [IO.FileSystemAclExtensions]::GetAccessControl($folderInfo)
    $unsafe = [IO.FileSystemAclExtensions]::GetAccessControl($folderInfo)
    $unsafe.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'),'Read','Allow'))
    [IO.FileSystemAclExtensions]::SetAccessControl($folderInfo,$unsafe)
    try { Assert-LocalRefusal } finally { $unsafe.SetSecurityDescriptorBinaryForm($original.GetSecurityDescriptorBinaryForm(),'Access')
        [IO.FileSystemAclExtensions]::SetAccessControl($folderInfo,$unsafe) }

    $backup=$env:OneDrive
    try { $env:OneDrive=$project; Assert-LocalRefusal } finally { $env:OneDrive=$backup }
    $env:POSTGRES_APP_FILE='synthetic'
    try { Assert-LocalRefusal } finally { $env:POSTGRES_APP_FILE=$null }
    $acl=Get-Acl $source
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new('S-1-5-32-545'),'Read','Allow'))
    Set-Acl $source $acl
    Assert-LocalRefusal
    $passed = $true
} finally {
    try {
        $target = Get-Item -Force -LiteralPath $base
        if ($target.Parent.FullName -ne [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -or
            $target.Name -notlike 'local231-?*' -or $target.LinkType) { throw 'Unexpected test directory' }
        Remove-Item -LiteralPath $target.FullName -Recurse -Force
    } catch {
        if ($passed) { throw }
        Write-Warning 'Synthetic test cleanup also failed'
    }
}
'Local input and cleanup PASS'
