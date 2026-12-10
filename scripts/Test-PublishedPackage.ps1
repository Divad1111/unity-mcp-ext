param(
    [ValidatePattern('^\d+\.\d+\.\d+(-[A-Za-z0-9.-]+)?$')][string]$Version = '1.1.1',
    [string]$UnityPath = 'C:\Program Files\Unity 2022.3.62f2\Editor\Unity.exe'
)
$ErrorActionPreference = 'Stop'
$taskRepository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskProject = Join-Path $taskRepository 'ReleaseValidation~'
$taskResults = Join-Path $taskRepository 'TestResults'
foreach ($taskDirectory in @('Assets\Editor','Packages','ProjectSettings')) {
    [IO.Directory]::CreateDirectory((Join-Path $taskProject $taskDirectory)) | Out-Null
}
[IO.Directory]::CreateDirectory($taskResults) | Out-Null
Copy-Item -LiteralPath (Join-Path $taskRepository 'unity-mcp-ext\ProjectSettings\ProjectVersion.txt') -Destination (Join-Path $taskProject 'ProjectSettings\ProjectVersion.txt')
$taskUrl = 'https://github.com/Divad1111/unity-mcp-ext.git?path=/unity-mcp-ext/Packages/com.project.performance-mcp#v' + $Version
@{ dependencies = @{ 'com.project.performance-mcp' = $taskUrl } } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $taskProject 'Packages\manifest.json') -Encoding utf8
$taskSource = @'
using System;
using System.IO;
using UnityEditor;
using UnityEditor.PackageManager;
using UnityEngine;
using Newtonsoft.Json.Linq;
public static class VerifyPublishedPackage {
    public static void Run() {
        try {
            var info=UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(PerformanceMCP.Editor.CaptureStore).Assembly);
            string project=Path.GetFullPath(Path.Combine(Application.dataPath,".."));
            var manifest=JObject.Parse(File.ReadAllText(Path.Combine(project,"Packages/manifest.json")));
            string url=(string)manifest["dependencies"]["com.project.performance-mcp"];
            string expected=url.Substring(url.LastIndexOf("#v",StringComparison.Ordinal)+2);
            if(info.version!=expected || info.source!=PackageSource.Git) throw new Exception("Wrong installed version or source: "+info.version+"/"+info.source);
            var result=PerformanceMCP.Editor.PerformanceQueryService.Execute("perf_get_capabilities",new JObject());
            if(!(bool)result["success"] || (string)result["data"]["packageVersion"]!=expected) throw new Exception(result.ToString());
            File.WriteAllText(Path.Combine(project,"published-package-verification.json"),new JObject { ["version"]=info.version,["source"]=info.source.ToString(),["capabilities"]=result }.ToString());
            Debug.Log("Published Performance MCP verified: "+info.version+" from "+info.source);
            EditorApplication.Exit(0);
        } catch(Exception error) { Debug.LogException(error); EditorApplication.Exit(1); }
    }
}
'@
[IO.File]::WriteAllText((Join-Path $taskProject 'Assets\Editor\VerifyPublishedPackage.cs'), $taskSource, [Text.UTF8Encoding]::new($false))
$taskResult = Join-Path $taskProject 'published-package-verification.json'
if (Test-Path -LiteralPath $taskResult) { Remove-Item -LiteralPath $taskResult }
$taskLog = Join-Path $taskResults ('Published-' + $Version + '.log')
$taskArguments = @('-batchmode','-nographics','-projectPath',('"'+$taskProject+'"'),'-executeMethod','VerifyPublishedPackage.Run','-logFile',('"'+$taskLog+'"'))
$taskProcess = Start-Process -FilePath $UnityPath -ArgumentList $taskArguments -WindowStyle Hidden -PassThru
$taskProcess.WaitForExit()
if ($taskProcess.ExitCode -ne 0 -or -not (Test-Path -LiteralPath $taskResult)) { throw "Published package validation failed; inspect $taskLog" }
Write-Output ([IO.File]::ReadAllText($taskResult))
