<#
.SYNOPSIS
  ExamOps PostgreSQL 逻辑备份（pg_dump -Fc -Z 6），支持轮转清理。

.DESCRIPTION
  认证仅通过 PGPASSWORD 环境变量或 ~/.pgpass 提供；脚本不保存任何真实口令或内网地址。
  目标文件先写 .tmp，校验非空后原子重命名为 .dump；清理时保留最近 MaxBackups 个备份。
  设置 ContainerName 后改用 docker exec 在容器内生成并 docker cp 取回，适配隔离容器（如 5434）。

.EXAMPLE
  $env:PGPASSWORD = '<from-secret-store>'
  .\scripts\backup-pg.ps1 -BackupDir 'Data/backup' -PgHost '127.0.0.1' -Port 5434 -Database examops_db -Username examops_app

.EXAMPLE
  .\scripts\backup-pg.ps1 -ContainerName examops-pg-temp -Port 5432 -Database examops_db -Username examops_app
#>
[CmdletBinding()]
param(
    [string]$BackupDir = $env:EXAMOPS_BACKUP_DIR,
    [string]$PgHost = $env:PGHOST,
    [string]$Port = $env:PGPORT,
    [string]$Database = $env:PGDATABASE,
    [string]$Username = $env:PGUSER,
    [int]$RetentionDays = 14,
    [int]$MaxBackups = 30,
    [string]$ContainerName = $env:EXAMOPS_PG_CONTAINER
)

$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($BackupDir)) { $BackupDir = Join-Path (Get-Location) 'Data/backup' }
if ([string]::IsNullOrWhiteSpace($PgHost)) { $PgHost = '127.0.0.1' }
if ([string]::IsNullOrWhiteSpace($Port)) { $Port = '5432' }
if ([string]::IsNullOrWhiteSpace($Database)) { $Database = 'examops_db' }
if ([string]::IsNullOrWhiteSpace($Username)) { $Username = 'examops_app' }
if ($RetentionDays -lt 1) { throw 'RetentionDays 必须 >= 1。' }
if ($MaxBackups -lt 1) { throw 'MaxBackups 必须 >= 1。' }

New-Item -ItemType Directory -Path $BackupDir -Force | Out-Null
$stamp = (Get-Date).ToUniversalTime().ToString('yyyyMMddTHHmmssZ')
$temporary = Join-Path $BackupDir "$stamp.tmp"
$destination = Join-Path $BackupDir "$stamp.dump"

function New-DumpArgs([string]$Target) {
    $result = @('-Fc', '-Z', '6', '--no-owner', '--no-privileges', '-f', $Target,
        '-h', $PgHost, '-p', $Port, '-U', $Username, $Database)
    return $result
}

try {
    if ([string]::IsNullOrWhiteSpace($ContainerName)) {
        $dumpArgs = New-DumpArgs $temporary
        & pg_dump @dumpArgs
        if ($LASTEXITCODE -ne 0) { throw "pg_dump 失败（退出码 $LASTEXITCODE）。" }
    }
    else {
        $remote = "/tmp/examops-backup-$stamp.dump"
        $dumpArgs = New-DumpArgs $remote
        $dockerArgs = @($ContainerName)
        if (-not [string]::IsNullOrEmpty($env:PGPASSWORD)) {
            $dockerArgs += @('-e', "PGPASSWORD=$env:PGPASSWORD")
        }
        $dockerArgs += 'pg_dump'
        & docker exec @dockerArgs @dumpArgs
        if ($LASTEXITCODE -ne 0) { throw "容器内 pg_dump 失败（退出码 $LASTEXITCODE）。" }
        & docker cp "$($ContainerName):$remote" $temporary
        if ($LASTEXITCODE -ne 0) { throw "docker cp 取回备份失败（退出码 $LASTEXITCODE）。" }
        & docker exec $ContainerName rm -f $remote | Out-Null
    }

    if (-not (Test-Path -LiteralPath $temporary)) { throw '未生成临时备份文件。' }
    if ((Get-Item -LiteralPath $temporary).Length -le 0) {
        Remove-Item -LiteralPath $temporary -Force
        throw '临时备份文件为空，已丢弃。'
    }
    Move-Item -LiteralPath $temporary -Destination $destination -Force
    Write-Host "备份完成：$destination"
}
catch {
    if (Test-Path -LiteralPath $temporary) { Remove-Item -LiteralPath $temporary -Force -ErrorAction SilentlyContinue }
    throw
}

$cutoff = (Get-Date).ToUniversalTime().AddDays(-$RetentionDays)
$backups = @(Get-ChildItem -LiteralPath $BackupDir -Filter '*.dump' -File | Sort-Object LastWriteTimeUtc -Descending)
$keepNames = @($backups | Select-Object -First $MaxBackups | ForEach-Object { $_.FullName })
foreach ($file in $backups) {
    if ($file.LastWriteTimeUtc -lt $cutoff -and $keepNames -notcontains $file.FullName) {
        Remove-Item -LiteralPath $file.FullName -Force
        Write-Host "已清理过期备份：$($file.Name)"
    }
}
