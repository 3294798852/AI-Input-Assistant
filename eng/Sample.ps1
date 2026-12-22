param([string]$Source, [string]$Target)
$ErrorActionPreference = 'Stop'
# The only packaged probe utterance is an existing SAPI synthetic sample, v02-1.
$html = Get-Content -Raw -LiteralPath $Source -Encoding utf8
$match = [regex]::Match($html, 'data-wave="v02-1\.wav">([A-Za-z0-9+/=]+)<')
if (!$match.Success) { throw 'Synthetic sample v02-1 missing' }
$wave = [Convert]::FromBase64String($match.Groups[1].Value)
for ($i=12; $i+8 -le $wave.Length; ) {
    $length = [BitConverter]::ToInt32($wave, $i+4)
    $tag = [Text.Encoding]::ASCII.GetString($wave,$i,4)
    if ($tag -eq 'data') {
        $file = [IO.File]::Create((Join-Path -Path $PWD.Path -ChildPath $Target))
        try { $file.Write($wave,$i+8,$length) } finally { $file.Dispose() }
        exit 0
    }
    $i += 8 + $length + ($length % 2)
}
throw 'PCM data missing'
