param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
$cases = Get-Content -LiteralPath (Join-Path $PSScriptRoot 'cases.json') -Encoding utf8 -Raw | ConvertFrom-Json
$folder = New-Item -ItemType Directory -Path $OutputDirectory -Force
$speech = New-Object -ComObject SAPI.SpVoice
$voice = $speech.GetVoices() | Where-Object { $_.GetDescription() -like 'Microsoft Huihui Desktop*' } | Select-Object -First 1
if ($null -eq $voice) { throw 'Microsoft Huihui Desktop voice is required.' }
$speech.Voice = $voice
$speech.Rate = 0
$speech.Volume = 100
for ($idx=0; $idx -lt $cases.voice.Count; $idx++) {
    foreach ($role in 0,1) {
        $file = Join-Path $folder.FullName ("v{0:00}-{1}.wav" -f ($idx+1),$role)
        $stream = New-Object -ComObject SAPI.SpFileStream
        $stream.Format.Type = 18
        $stream.Open($file,3,$false)
        try {
            $speech.AudioOutputStream = $stream
            [void]$speech.Speak([string]$cases.voice[$idx][$role+2],0)
        } finally {
            $stream.Close()
        }
    }
}
