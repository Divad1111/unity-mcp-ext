param(
    [Parameter(Mandatory = $true)][string]$ProjectPath,
    [ValidatePattern('^\d+\.\d+\.\d+(-[A-Za-z0-9.-]+)?$')][string]$Version = '1.1.1'
)
$ErrorActionPreference = 'Stop'
$taskProject = [IO.Path]::GetFullPath($ProjectPath)
$taskManifest = Join-Path $taskProject 'Packages\manifest.json'
if (-not (Test-Path -LiteralPath $taskManifest)) { throw "Unity manifest not found: $taskManifest" }
$taskOriginal = [IO.File]::ReadAllText($taskManifest)
$taskParsed = $taskOriginal | ConvertFrom-Json
if ($null -eq $taskParsed.dependencies) { throw 'The Unity manifest has no dependencies object.' }
$taskUrl = 'https://github.com/Divad1111/unity-mcp-ext.git?path=/unity-mcp-ext/Packages/com.project.performance-mcp#v' + $Version
$taskPattern = '"com\.project\.performance-mcp"\s*:\s*"[^"]*"'
if ([regex]::IsMatch($taskOriginal, $taskPattern)) {
    $taskUpdated = [regex]::Replace($taskOriginal, $taskPattern, ('"com.project.performance-mcp": "' + $taskUrl + '"'))
} else {
    $taskParsed.dependencies | Add-Member -NotePropertyName 'com.project.performance-mcp' -NotePropertyValue $taskUrl
    $taskUpdated = $taskParsed | ConvertTo-Json -Depth 30
}
if ($taskUpdated -eq $taskOriginal) { Write-Output "Already configured: $taskUrl"; return }
$taskBackupDir = Join-Path $taskProject 'Library\PerformanceMCP'
[IO.Directory]::CreateDirectory($taskBackupDir) | Out-Null
$taskBackup = Join-Path $taskBackupDir ('manifest-before-update-' + [guid]::NewGuid().ToString('N') + '.json')
[IO.File]::WriteAllText($taskBackup, $taskOriginal, [Text.UTF8Encoding]::new($false))
[IO.File]::WriteAllText($taskManifest, $taskUpdated, [Text.UTF8Encoding]::new($false))
Write-Output "Configured Performance MCP $Version. Unity will resolve the changed Git revision when it refreshes packages."
Write-Output "Manifest: $taskManifest"
Write-Output "Backup: $taskBackup"
