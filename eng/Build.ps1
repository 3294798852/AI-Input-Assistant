param([ValidateSet('Debug','Release')] [string]$Configuration = 'Debug', [switch]$Restore)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Environment.ps1"
Push-Location $repoRoot
try {
    if ($Restore) {
        dotnet restore InputAssistant.slnx --locked-mode
        if ($LASTEXITCODE) { throw "依赖还原失败" }
    }
    dotnet build InputAssistant.slnx -c $Configuration --no-restore --nologo
    if ($LASTEXITCODE) { throw "构建失败" }
    dotnet test InputAssistant.slnx -c $Configuration --no-build --nologo
    if ($LASTEXITCODE) { throw "测试失败" }
} finally {
    Pop-Location
}
