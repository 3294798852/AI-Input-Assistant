# 项目内生效，不更改系统 PATH 或用户 NuGet 设置。
$repoRoot = Split-Path -Parent $PSScriptRoot
$localTools = Join-Path $repoRoot 'local'
$localSdk = Join-Path $localTools 'dotnet'
if (Test-Path -LiteralPath (Join-Path $localSdk 'dotnet.exe')) {
    $env:DOTNET_ROOT = $localSdk
    if (($env:PATH -split ';')[0] -ne $localSdk) { $env:PATH = "$localSdk;$env:PATH" }
}
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_CLI_HOME = Join-Path $localTools 'home'
$env:NUGET_PACKAGES = Join-Path $localTools 'packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $localTools 'http'
$env:DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE = '1'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
