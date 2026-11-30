param(
    [string]$UnityPath = 'C:\Program Files\Unity 2022.3.62f2\Editor\Unity.exe',
    [ValidateSet('EditMode', 'PlayMode')][string]$Platform = 'EditMode'
)
$ErrorActionPreference = 'Stop'
$taskRepository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskProject = Join-Path $taskRepository 'ValidationProject~'
$taskResults = Join-Path $taskRepository 'TestResults'
$taskPackage = Join-Path $taskRepository 'unity-mcp-ext\Packages\com.project.performance-mcp'
if (-not (Test-Path -LiteralPath $UnityPath)) { throw "Unity executable not found: $UnityPath" }
foreach ($taskFolder in @('Assets', 'Packages', 'ProjectSettings')) {
    New-Item -ItemType Directory -Force -Path (Join-Path $taskProject $taskFolder) | Out-Null
}
New-Item -ItemType Directory -Force -Path $taskResults | Out-Null
Copy-Item -LiteralPath (Join-Path $taskRepository 'unity-mcp-ext\ProjectSettings\ProjectVersion.txt') -Destination (Join-Path $taskProject 'ProjectSettings\ProjectVersion.txt')
# Compile the optional real-runtime Demo without installing a Lua plugin. Its missing-runtime path must stay optional.
$taskDemoDestination = Join-Path $taskProject 'Assets\PerformanceMCPDemo'
[IO.Directory]::CreateDirectory($taskDemoDestination) | Out-Null
Get-ChildItem -LiteralPath (Join-Path $taskPackage 'Samples~\Demo') -File | Copy-Item -Destination $taskDemoDestination -Force
$taskManifest = @{
    dependencies = @{
        'com.project.performance-mcp' = 'file:' + $taskPackage.Replace('\', '/')
        'com.coplaydev.unity-mcp' = 'https://github.com/CoplayDev/unity-mcp.git?path=/MCPForUnity#81542a7e86292b5c4c21b1782c5af23b567f45ce'
        'com.unity.test-framework' = '1.1.33'
        'com.unity.nuget.newtonsoft-json' = '3.0.2'
    }
    testables = @('com.project.performance-mcp')
}
$taskManifest | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $taskProject 'Packages\manifest.json') -Encoding utf8
$taskLog = Join-Path $taskResults ($Platform + '.log')
$taskXml = Join-Path $taskResults ($Platform + '.xml')
if (Test-Path -LiteralPath $taskXml) { Remove-Item -LiteralPath $taskXml }
$taskArguments = @('-batchmode', '-nographics', '-projectPath', ('"' + $taskProject + '"'), '-runTests', '-testPlatform', $Platform, '-testResults', ('"' + $taskXml + '"'), '-logFile', ('"' + $taskLog + '"'))
$taskProcess = Start-Process -FilePath $UnityPath -ArgumentList $taskArguments -WindowStyle Hidden -PassThru
$taskProcess.WaitForExit()
if ($taskProcess.ExitCode -ne 0) { throw "Unity tests failed ($($taskProcess.ExitCode)); inspect $taskLog" }
if (-not (Test-Path -LiteralPath $taskXml)) { throw "Unity exited without test results; inspect $taskLog" }
[xml]$taskReport = Get-Content -LiteralPath $taskXml -Raw
if ($taskReport.'test-run'.result -ne 'Passed') { throw "Test result was $($taskReport.'test-run'.result); inspect $taskXml" }
Write-Output "$Platform passed: $($taskReport.'test-run'.passed) tests. Results: $taskXml"
