param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/Environment.ps1"

# Only CPU inference tools. No weights or user-supplied model directories.
$tag = 'b13628'
$runtime = Join-Path $localTools "llama-$tag"
$selected = '^(ggml[-\w]*\.dll|libomp\.dll|llama(-common|-server-impl)?\.dll|llama-server\.exe|mtmd\.dll|LICENSE-LLVM-OpenMP)$'
if (!(Test-Path -LiteralPath "$runtime/llama-server.exe")) {
    $name = "llama-$tag-bin-win-cpu-x64.zip"
    $archive = Join-Path $localTools $name
    Invoke-WebRequest "https://github.com/ggml-org/llama.cpp/releases/download/$tag/$name" -OutFile $archive
    try {
        if ((Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash -ne
            'dfd3e2d5cc0b3ffb178f1c007fc3e2494ed83c4444f0712428bc2de2de74a284') { throw 'llama.cpp 运行库校验失败' }
        $zip = [IO.Compression.ZipFile]::OpenRead($archive)
        try {
            New-Item -ItemType Directory -Path $runtime -Force | Out-Null
            $entries = $zip.Entries | Where-Object Name -Match $selected | Sort-Object { $_.Name -eq 'llama-server.exe' }
            foreach ($entry in $entries) {
                [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $runtime $entry.Name), $true)
            }
        } finally { $zip.Dispose() }
    } finally { Remove-Item -LiteralPath $archive }
}
$runner = New-Item -ItemType Directory -Path "$Destination/runtime"
Get-ChildItem -LiteralPath $runtime -File | Where-Object Name -Match $selected |
    Copy-Item -Destination $runner.FullName

$notices = New-Item -ItemType Directory -Path "$Destination/licenses"
$cache = New-Item -ItemType Directory -Path "$localTools/notices" -Force
$sources = @{
    'NAudio.txt' = 'naudio/NAudio/012a90bab78724d0ba0c02c65f7cec107218fdde/LICENSE'
    'sherpa-onnx.txt' = 'k2-fsa/sherpa-onnx/4d40f91e0ddedf4bc7937aee5a2ca5862785a745/LICENSE'
    'SQLitePCLRaw.txt' = 'ericsink/SQLitePCL.raw/ed046114d5a30534e13294d94d78eb73de896ad4/LICENSE.TXT'
    'ONNX-Runtime.txt' = 'microsoft/onnxruntime/v1.28.2/LICENSE'
    'ONNX-Runtime-ThirdPartyNotices.txt' = 'microsoft/onnxruntime/v1.28.2/ThirdPartyNotices.txt'
    'llama.cpp.txt' = 'ggml-org/llama.cpp/b13628/LICENSE'
    'CsWin32.txt' = 'microsoft/CsWin32/8475a466e1cf20b401dd3a352f969c25266ff7ed/LICENSE'
    'dotnet-9.txt' = 'dotnet/runtime/9d5a6a9aa463d6d10b0b0ba6d5982cc82f363dc3/LICENSE.TXT'
}
foreach ($file in $sources.Keys) {
    $src = Join-Path $cache.FullName $file
    if (!(Test-Path -LiteralPath $src)) {
        Invoke-WebRequest "https://raw.githubusercontent.com/$($sources[$file])" -OutFile "$src.partial"
        Move-Item -LiteralPath "$src.partial" -Destination $src -Force
    }
    Copy-Item -LiteralPath $src -Destination $notices.FullName
}
$fx = "$env:NUGET_PACKAGES/microsoft.netcore.app.runtime.win-x64/10.0.16"
Copy-Item -LiteralPath "$fx/LICENSE.TXT" -Destination "$notices/dotnet.txt"
Copy-Item -LiteralPath "$fx/THIRD-PARTY-NOTICES.TXT" -Destination "$notices/dotnet-ThirdPartyNotices.txt"
Copy-Item -LiteralPath "$env:NUGET_PACKAGES/microsoft.windowsdesktop.app.runtime.win-x64/10.0.16/LICENSE" -Destination "$notices/windowsdesktop.txt"
Copy-Item -LiteralPath "$repoRoot/src/Desktop/Theme/Fluent-System-Icons.txt" -Destination $notices.FullName
Copy-Item -LiteralPath "$repoRoot/LICENSE" -Destination "$Destination/LICENSE.txt"
$guide = Get-Content -LiteralPath "$repoRoot/docs/09-试用指南.md" -Raw -Encoding utf8
$guide = $guide -replace '(?m)^#{1,3} ','' -replace '`','' -replace '\[([^\]]+)\]\((https?://[^)]+)\)','$1 $2'
Set-Content -LiteralPath "$Destination/使用说明.txt" -Value $guide -Encoding utf8BOM -NoNewline
