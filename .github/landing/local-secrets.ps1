# Этот файл подключается только в локальном режиме. Секреты не передаются через параметры.
function Assert-LandingPath([string]$Path) {
    $item = Get-Item -Force -LiteralPath $Path -ErrorAction Stop
    if ($item.LinkType -or ($item.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Ссылка запрещена' }
}

function Assert-LandingAccess([string]$Path, [Security.Principal.SecurityIdentifier]$Sid) {
    Assert-LandingPath $Path
    $acl = Get-Acl -LiteralPath $Path
    $rules = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $Sid -or $rules.Count -ne 1 -or
        $rules[0].IdentityReference -ne $Sid -or $rules[0].AccessControlType -ne 'Allow' -or
        $rules[0].FileSystemRights -ne 'FullControl') { throw 'Неверные права' }
}

function Read-LandingPasswords([string]$Path) {
    Assert-LandingPath $Path
    if ([IO.FileInfo]::new($Path).Length -gt 8192) { throw 'Размер' }
    $values = @{}
    foreach ($line in [IO.File]::ReadAllLines($Path, [Text.UTF8Encoding]::new($false,$true))) {
        if ($line -cnotmatch '\APOSTGRES_(OWNER|APP)_PASSWORD=([!-~]+)\z' -or $values.ContainsKey($Matches[1])) {
            throw 'Формат'
        }
        $values.Add($Matches[1],$Matches[2])
    }
    if ($values.Count -ne 2 -or $values.OWNER.Equals($values.APP)) { throw 'Нужны разные пароли' }
    return $values
}

function New-LandingPair([string]$Root, [hashtable]$Passwords, [Security.Principal.SecurityIdentifier]$Sid) {
    $id = [guid]::NewGuid().ToString('N')
    $dir = Join-Path $Root $id
    [void][IO.Directory]::CreateDirectory($dir)
    Assert-LandingAccess $dir $Sid
    foreach ($key in 'OWNER','APP') {
        $file = Join-Path $dir $key
        $stream = [IO.File]::Open($file,'CreateNew','Write','None')
        try {
            Assert-LandingAccess $file $Sid
            $stream.Write([Text.Encoding]::UTF8.GetBytes($Passwords[$key]))
            $stream.Flush($true)
        } finally { $stream.Dispose() }
    }
    return $id
}

function Set-LandingPointer([string]$Root, [string]$Name, [string]$Id) {
    $temp = Join-Path $Root ([guid]::NewGuid().ToString('N'))
    [IO.File]::WriteAllText($temp,$Id)
    [IO.File]::Move($temp,(Join-Path $Root $Name),$true)
}

function Get-LandingPair([string]$Root, [string]$Name, [Security.Principal.SecurityIdentifier]$Sid) {
    $pointer = Join-Path $Root $Name
    Assert-LandingAccess $pointer $Sid
    $id = [IO.File]::ReadAllText($pointer)
    if ($id -cnotmatch '\A[0-9a-f]{32}\z') { throw 'Версия' }
    $dir = Join-Path $Root $id
    Assert-LandingAccess $dir $Sid
    $pair = @{ Id=$id }
    foreach ($key in 'OWNER','APP') {
        $pair[$key] = Join-Path $dir $key
        Assert-LandingAccess $pair[$key] $Sid
    }
    return $pair
}

function Test-LandingPair([hashtable]$Pair, [hashtable]$Passwords) {
    foreach ($key in 'OWNER','APP') {
        if (![IO.File]::ReadAllText($Pair[$key]).Equals($Passwords[$key])) { return $false }
    }
    return $true
}

function Initialize-LandingSecrets {
    param([string]$Project, [string]$Root, [ValidateSet('Use','Stage','Activate','Rollback','CancelStage')][string]$Action='Use',
        [ref]$Lease)
    $ErrorActionPreference = 'Stop'
    try {
        if (!$IsWindows -or $env:CI -or $env:GITHUB_ACTIONS -or
            $null -ne $env:POSTGRES_OWNER_PASSWORD -or $null -ne $env:POSTGRES_APP_PASSWORD -or
            $null -ne $env:POSTGRES_PASSWORD -or $null -ne $env:COMPOSE_DISABLE_ENV_FILE) { throw 'Окружение' }
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
        if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($Root)).DriveType -ne 'Fixed') { throw 'Диск' }
        foreach ($base in $Project,$env:OneDrive,$env:OneDriveConsumer,$env:OneDriveCommercial) {
            if ($base -and ($Root+'\').StartsWith($base.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) {
                throw 'Каталог'
            }
        }
        for ($parent = [IO.Directory]::GetParent($Root); $parent; $parent = $parent.Parent) {
            Assert-LandingPath $parent.FullName
        }
        if (![IO.Directory]::Exists($Root)) {
            $acl = [Security.AccessControl.DirectorySecurity]::new()
            $acl.SetOwner($sid)
            $acl.SetAccessRuleProtection($true,$false)
            $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new(
                $sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
            [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($Root),$acl)
        }
        Assert-LandingAccess $Root $sid
        if (!(Get-Acl -LiteralPath $Root).AreAccessRulesProtected) { throw 'Наследование' }
        $lock = [IO.File]::Open((Join-Path $Root 'lock'),'OpenOrCreate','ReadWrite','None')
        try {
            $passwords = Read-LandingPasswords (Join-Path $Project '.env.local')
            $current = Join-Path $Root 'current'
            if (![IO.File]::Exists($current)) {
                if ($Action -ne 'Use' -or $null -ne $env:POSTGRES_OWNER_FILE -or $null -ne $env:POSTGRES_APP_FILE -or
                    @(Get-ChildItem -Force -LiteralPath $Root).Count -ne 1) { throw 'Незавершённая подготовка' }
                Set-LandingPointer $Root current (New-LandingPair $Root $passwords $sid)
            }
            $pair = Get-LandingPair $Root current $sid
            foreach ($key in 'OWNER','APP') {
                $path = [Environment]::GetEnvironmentVariable("POSTGRES_${key}_FILE")
                if ($null -ne $path -and $path -cne $pair[$key]) { throw 'Подмена пути' }
            }
            $pending = Join-Path $Root 'pending'
            if ($Action -eq 'CancelStage') {
                if (!(Test-LandingPair $pair $passwords)) { throw 'Восстановите текущую пару' }
                Set-LandingPointer $Root pending $pair.Id
                return
            }
            if ($Action -eq 'Stage') {
                foreach ($key in 'OWNER','APP') {
                    if ($passwords.Values -ccontains [IO.File]::ReadAllText($pair[$key])) { throw 'Повтор пароля' }
                }
                if ([IO.File]::Exists($pending)) {
                    $staged = Get-LandingPair $Root pending $sid
                    if ($staged.Id -ne $pair.Id) {
                        if (Test-LandingPair $staged $passwords) { return }
                        throw 'Ротация уже начата'
                    }
                }
                Set-LandingPointer $Root pending (New-LandingPair $Root $passwords $sid)
                return
            }
            if ($Action -ne 'Use') {
                $target = if ($Action -eq 'Activate') { 'pending' } else { 'previous' }
                $next = Get-LandingPair $Root $target $sid
                if ($next.Id -eq $pair.Id -or !(Test-LandingPair $next $passwords)) { throw 'Версия не совпала' }
                if ($Action -eq 'Activate') { Set-LandingPointer $Root previous $pair.Id }
                Set-LandingPointer $Root current $next.Id
                $pair = $next
                Set-LandingPointer $Root pending $pair.Id
            }
            if ([IO.File]::Exists($pending) -and (Get-LandingPair $Root pending $sid).Id -ne $pair.Id) {
                throw 'Не завершена ротация'
            }
            if (!(Test-LandingPair $pair $passwords)) { throw 'Требуется ротация' }
            $env:POSTGRES_OWNER_FILE = $pair.OWNER
            $env:POSTGRES_APP_FILE = $pair.APP
            # Вызывающий сценарий удерживает блокировку до конца проверки и запуска Compose.
            if ($null -ne $Lease) { $Lease.Value = $lock; $lock = $null }
        } finally { if ($lock) { $lock.Dispose() } }
    } catch {
        throw 'Секреты PostgreSQL [***]. Проверьте формат, права, окружение и состояние ротации. Запуск остановлен.'
    }
}
