[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Environment.ps1"
Push-Location $repoRoot
try {
    $version = ([xml](Get-Content -LiteralPath src/Desktop/Desktop.csproj -Raw)).Project.PropertyGroup.Version
    $name = "AI-Input-Assistant-$version-win-x64"
    $stage = New-Item -ItemType Directory -Path (Join-Path $repoRoot ("tmp/package-" + [guid]::NewGuid().ToString('N')))
    $app = Join-Path $stage.FullName $name
    $out = New-Item -ItemType Directory -Path "$repoRoot/artifacts" -Force
    $archive = Join-Path $out.FullName "$name.zip"
    # Publish only after a locked restore from Setup.ps1 or Build.ps1 -Restore.
    dotnet publish src/Desktop/Desktop.csproj -c Release -r win-x64 --self-contained true --no-restore --nologo `
        -p:DebugType=None -p:DebugSymbols=false -p:CopyOutputSymbolsToPublishDirectory=false `
        -p:SatelliteResourceLanguages=zh-Hans -o $app
    if ($LASTEXITCODE) { throw 'Windows 发布失败' }
    & "$PSScriptRoot/PackageFiles.ps1" -Destination $app
    foreach ($expected in 'InputAssistant.Desktop.exe','sherpa-onnx-c-api.dll','onnxruntime.dll','runtime/llama-server.exe') {
        if (!(Test-Path -LiteralPath (Join-Path $app $expected) -PathType Leaf)) { throw "缺少 $expected" }
    }
    $extra = Get-ChildItem -LiteralPath $app -File -Recurse |
        Where-Object { $_.Extension -notin '.dll','.exe','.txt','.dat' -and $_.Name -ne 'LICENSE-LLVM-OpenMP' }
    if ($extra) { throw "需要检查发布目录中的额外文件 $($extra.Name)" }
    $pending = Join-Path $stage.FullName "$name.zip"
    [IO.Compression.ZipFile]::CreateFromDirectory($app, $pending, [IO.Compression.CompressionLevel]::Optimal, $true)
    Move-Item -LiteralPath $pending -Destination $archive -Force
    Get-Item -LiteralPath $archive | Select-Object FullName,Length
} finally {
    Pop-Location
    if ($stage -and (Resolve-Path -LiteralPath $stage.FullName).Path -eq $stage.FullName -and
        $stage.Parent.FullName -eq (Join-Path $repoRoot 'tmp') -and $stage.Name -match '^package-[a-f0-9]{32}$' -and !$stage.LinkType) {
        Remove-Item -LiteralPath $stage.FullName -Recurse -Force
    }
}
