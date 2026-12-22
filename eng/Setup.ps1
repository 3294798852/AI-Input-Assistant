$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$sdk = (Get-Content -Raw -LiteralPath "$root/global.json" | ConvertFrom-Json).sdk.version
$dest = Join-Path $root 'local/dotnet'
if (!(Test-Path -LiteralPath "$dest/sdk/$sdk")) {
    $installed = Get-Command dotnet -ErrorAction SilentlyContinue
    if (!$installed -or !(dotnet --list-sdks | Where-Object { $_.StartsWith("$sdk ") })) {
        $meta = Invoke-RestMethod 'https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json'
        $pkg = $meta.releases.sdks | Where-Object version -EQ $sdk | Select-Object -First 1
        $file = $pkg.files | Where-Object { $_.rid -eq 'win-x64' -and $_.url.EndsWith('.zip') } | Select-Object -First 1
        if (!$file) { throw "找不到 SDK $sdk 的 Windows x64 包" }
        $tmp = Join-Path $root ("tmp/sdk-" + [guid]::NewGuid().ToString('N') + '.zip')
        New-Item -ItemType Directory -Path (Split-Path $tmp),$dest -Force | Out-Null
        try {
            Invoke-WebRequest -Uri $file.url -OutFile $tmp
            if ((Get-FileHash -Algorithm SHA512 -LiteralPath $tmp).Hash -ne $file.hash) { throw 'SDK 校验失败' }
            [System.IO.Compression.ZipFile]::ExtractToDirectory($tmp,$dest,$true)
        } finally {
            if (Test-Path -LiteralPath $tmp) { Remove-Item -LiteralPath $tmp }
        }
    }
}
& "$PSScriptRoot/Build.ps1" -Restore
