# Only the launcher can open the full file. No input from the shell or legacy password files.
function Assert-LandingPath([string]$Path) {
    $item = Get-Item -Force -LiteralPath $Path -ErrorAction Stop
    if ($item.LinkType -or ($item.Attributes -band ([IO.FileAttributes]::ReparsePoint -bor [IO.FileAttributes]::Offline))) {
        throw 'Ссылка или облачный файл'
    }
}

function Assert-LandingAccess([string]$Path, [Security.Principal.SecurityIdentifier]$Sid) {
    Assert-LandingPath $Path
    $acl = Get-Acl -LiteralPath $Path
    $rules = $acl.GetAccessRules($true, $true, [Security.Principal.SecurityIdentifier])
    if ($acl.GetOwner([Security.Principal.SecurityIdentifier]) -ne $Sid -or $rules.Count -ne 1 -or
        $rules[0].IdentityReference -ne $Sid -or $rules[0].AccessControlType -ne 'Allow' -or
        $rules[0].FileSystemRights -ne 'FullControl') { throw 'Неверные права' }
}

function Assert-PrivateLocation([string]$Path) {
    $path = [IO.Path]::GetFullPath($Path)
    if ([IO.DriveInfo]::new([IO.Path]::GetPathRoot($path)).DriveType -ne 'Fixed' -or
        $path -match '[\\/](OneDrive[^\\/]*|Dropbox|Google Drive|iCloudDrive|wwwroot|public|bin|obj|artifacts)([\\/]|$)') {
        throw 'Небезопасный путь'
    }
    $bases = @($env:OneDrive,$env:OneDriveConsumer,$env:OneDriveCommercial,$env:PUBLIC)
    $sync = 'HKCU:\Software\SyncEngines\Providers'
    if (Test-Path -LiteralPath $sync) {
        $bases += @(Get-ChildItem -LiteralPath $sync -Recurse | ForEach-Object { $_.GetValue('MountPoint') })
    }
    foreach ($base in $bases) {
        if ($base -and ($path+'\').StartsWith($base.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) {
            throw 'Синхронизация'
        }
    }
    for ($item = [IO.DirectoryInfo]::new($path); $item; $item = $item.Parent) {
        Assert-LandingPath $item.FullName
    }
}

function New-ProtectedDirectory([string]$Path,[Security.Principal.SecurityIdentifier]$Sid) {
    $acl = [Security.AccessControl.DirectorySecurity]::new()
    $acl.SetOwner($Sid)
    $acl.SetAccessRuleProtection($true,$false)
    $acl.AddAccessRule([Security.AccessControl.FileSystemAccessRule]::new($Sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow'))
    [IO.FileSystemAclExtensions]::Create([IO.DirectoryInfo]::new($Path),$acl)
    Assert-LandingAccess $Path $Sid
}

function Remove-RoleProjection([string]$Directory,[Security.Principal.SecurityIdentifier]$Sid) {
    Assert-LandingAccess $Directory $Sid
    foreach ($name in 'web','owner','app') {
        $path = Join-Path $Directory $name
        if ([IO.File]::Exists($path)) {
            Assert-LandingAccess $path $Sid
            [IO.File]::Delete($path)
        }
    }
    [IO.Directory]::Delete($Directory,$false)
}

function Close-LandingSecrets($Lease) {
    try {
        if ($Lease.Directory) { Remove-RoleProjection $Lease.Directory $Lease.Sid }
    } finally {
        $env:POSTGRES_OWNER_FILE=$null
        $env:POSTGRES_APP_FILE=$null
        $env:POSTGRES_WEB_FILE=$null
        $env:COMPOSE_DISABLE_ENV_FILE=$null
        $Lease.Lock.Dispose()
    }
}

function Initialize-LandingSecrets([string]$Project,[string]$Root,[ref]$Lease) {
    $ErrorActionPreference='Stop'
    $state=$null
    try {
        if (!$IsWindows -or $env:CI -or $env:GITHUB_ACTIONS -or
            (Get-ChildItem Env: | Where-Object Name -Match '^(POSTGRES_(APP|OWNER|WEB|PASSWORD|USER)|POSTGRES__(APPLICATION|MIGRATIONS)|BLS(_|$)|FRED(_|$)|NEWS__(BLS|FRED)|COMPOSE_DISABLE_ENV_FILE)')) {
            throw 'Конфликт источников'
        }
        $sid = [Security.Principal.WindowsIdentity]::GetCurrent().User
        $project = [IO.Path]::GetFullPath($Project)
        $sourceDir = Join-Path $project 'src/Simulator.Hosting'
        $file = Join-Path $sourceDir 'appsettings.secrets.json'
        Assert-PrivateLocation $sourceDir
        Assert-LandingAccess $sourceDir $sid
        Assert-LandingAccess $file $sid
        if ((Test-Path -LiteralPath (Join-Path $project '.env.local')) -or
            ($Root+'\').StartsWith($project.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)) { throw 'Конфликт' }
        Assert-PrivateLocation (Split-Path -Parent $Root)
        if (!(Test-Path -LiteralPath $Root)) { New-ProtectedDirectory $Root $sid }
        Assert-PrivateLocation $Root
        Assert-LandingAccess $Root $sid
        $lock = [IO.File]::Open((Join-Path $Root 'launch.lock'),'OpenOrCreate','ReadWrite','None')
        $state = [pscustomobject]@{Lock=$lock;Directory=$null;Sid=$sid}
        foreach ($old in [IO.Directory]::GetDirectories($Root)) {
            if ([IO.Path]::GetFileName($old) -cnotmatch '^run-[0-9a-f]{32}$') { throw 'Неизвестный комплект' }
            Remove-RoleProjection $old $sid
        }
        $directory = Join-Path $Root ('run-'+[guid]::NewGuid().ToString('N'))
        New-ProtectedDirectory $directory $sid
        $state.Directory = $directory
        dotnet run --file "$PSScriptRoot/PrepareRoles.cs" --configuration Release --no-launch-profile -- $file $directory *> $null
        if ($LASTEXITCODE) { throw 'Неверный источник' }
        foreach ($role in 'owner','app','web') {
            $projection=Join-Path $directory $role
            Assert-LandingAccess $projection $sid
            Set-Item "Env:POSTGRES_$($role.ToUpperInvariant())_FILE" $projection
        }
        $env:COMPOSE_DISABLE_ENV_FILE='1'
        $Lease.Value=$state
    } catch {
        if ($state) { Close-LandingSecrets $state }
        throw 'Подготовка локальных учётных данных отклонена [***]'
    }
}
