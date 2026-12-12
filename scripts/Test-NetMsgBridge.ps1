param(
    [string]$ComLibPath = 'G:\sanguo_old\client_code\develop\ComLib'
)
$ErrorActionPreference = 'Stop'
$taskRepository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$taskComLib = (Resolve-Path -LiteralPath $ComLibPath).Path
$taskChecks = Join-Path $taskRepository 'unity-mcp-ext\Packages\com.project.performance-mcp\Tests~'
$taskBuild = Join-Path $taskRepository '.utmp\NetMsgBridgeChecks'
$taskStubs = Join-Path $taskBuild 'Stubs'
$taskResults = Join-Path $taskRepository 'TestResults'
foreach ($taskDirectory in @($taskBuild, $taskStubs, $taskResults)) {
    [IO.Directory]::CreateDirectory($taskDirectory) | Out-Null
}
function ConvertTo-XmlPath([string]$Value) {
    [Security.SecurityElement]::Escape([IO.Path]::GetFullPath($Value).Replace('\','/'))
}
$taskRuntimePath = ConvertTo-XmlPath (Join-Path $taskComLib 'HonorNetMsgLogger\Runtime')
$taskCheckSource = ConvertTo-XmlPath (Join-Path $taskChecks 'HonorNetMsgBridgeChecks.cs')
$taskStubSource = ConvertTo-XmlPath (Join-Path $taskChecks 'HonorNetMsgUnityStubs.cs')
$taskCore = Join-Path $taskComLib '..\ComLibDllExports\HonorCore.dll'
$taskMapping = Join-Path $taskComLib 'HonorCore\Dll\KVMessageMapPB.dll'
$taskJson = Join-Path $taskComLib 'HonorGraphics\packages\Newtonsoft.Json.13.0.4\lib\net45\Newtonsoft.Json.dll'
foreach ($taskDependency in @($taskCore, $taskMapping, $taskJson)) {
    if (-not (Test-Path -LiteralPath $taskDependency)) { throw "Missing dependency: $taskDependency" }
}
$taskCorePath = ConvertTo-XmlPath $taskCore
$taskMappingPath = ConvertTo-XmlPath $taskMapping
$taskJsonPath = ConvertTo-XmlPath $taskJson
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <TargetFramework>net461</TargetFramework><LangVersion>latest</LangVersion>
    <AssemblyName>UnityEngine.CoreModule</AssemblyName><AssemblyVersion>0.0.0.0</AssemblyVersion>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems><AutomaticallyUseReferenceAssemblyPackages>false</AutomaticallyUseReferenceAssemblyPackages>
    <NuGetAudit>false</NuGetAudit><NoWarn>CS0067</NoWarn>
  </PropertyGroup>
  <ItemGroup><Compile Include="$taskStubSource" /></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $taskStubs 'UnityStubs.csproj') -Encoding utf8
@"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType><TargetFramework>net461</TargetFramework><LangVersion>latest</LangVersion>
    <EnableDefaultCompileItems>false</EnableDefaultCompileItems><AutomaticallyUseReferenceAssemblyPackages>false</AutomaticallyUseReferenceAssemblyPackages><NuGetAudit>false</NuGetAudit>
  </PropertyGroup>
  <ItemGroup>
    <Compile Include="$taskRuntimePath/**/*.cs" /><Compile Include="$taskCheckSource" />
    <ProjectReference Include="Stubs/UnityStubs.csproj" />
    <Reference Include="HonorCore"><HintPath>$taskCorePath</HintPath></Reference>
    <Reference Include="KVMessageMapPB"><HintPath>$taskMappingPath</HintPath></Reference>
    <Reference Include="Newtonsoft.Json"><HintPath>$taskJsonPath</HintPath></Reference>
  </ItemGroup>
</Project>
"@ | Set-Content -LiteralPath (Join-Path $taskBuild 'BridgeChecks.csproj') -Encoding utf8
'<configuration><packageSources><clear /></packageSources></configuration>' |
    Set-Content -LiteralPath (Join-Path $taskBuild 'NuGet.Config') -Encoding utf8
& dotnet run --project (Join-Path $taskBuild 'BridgeChecks.csproj') 2>&1 |
    Tee-Object -FilePath (Join-Path $taskResults 'NetworkLogBridge.log')
if ($LASTEXITCODE -ne 0) { throw "Honor query bridge integration checks failed ($LASTEXITCODE)." }
