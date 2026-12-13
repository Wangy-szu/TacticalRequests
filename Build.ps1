param([string]$GameDirectory = 'E:\SteamLibrary\steamapps\common\Slay the Spire 2',
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'dist'), [switch]$OfflineVoiceInputs)
$ErrorActionPreference = 'Stop'
& (Join-Path $PSScriptRoot 'Prepare-OfflineVoice.ps1') -Offline:$OfflineVoiceInputs
dotnet build (Join-Path $PSScriptRoot 'TacticalRequests.csproj') -c Release "-p:GameDirectory=$GameDirectory" -p:EnableSoloTesting=false --nologo
if ($LASTEXITCODE -ne 0) { throw 'Build failed' }
dotnet run --project (Join-Path $PSScriptRoot 'tests\TacticalRequests.Tests.csproj') -c Release
if ($LASTEXITCODE -ne 0) { throw 'Logic tests failed' }
$package = Join-Path $OutputDirectory 'TacticalRequests'
New-Item -ItemType Directory -Force $package | Out-Null
$allowedFiles = @('TacticalRequests.dll', 'TacticalRequests.json', 'README.md', 'HELP-CATALOG.md')
$unexpectedFiles = @(Get-ChildItem -LiteralPath $package -Force | Where-Object {
    if ($_.PSIsContainer) { $_.Name -ne 'VoicePack' } else { $_.Name -notin $allowedFiles }
})
if ($unexpectedFiles.Count -gt 0) {
    throw ('Package contains unapproved files or directories: ' + ($unexpectedFiles.Name -join ', '))
}
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'bin\Release\net9.0\TacticalRequests.dll') -Destination $package -Force
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'TacticalRequests.json'), (Join-Path $PSScriptRoot 'README.md'), (Join-Path $PSScriptRoot 'HELP-CATALOG.md') -Destination $package -Force
$voiceDest = Join-Path $package 'VoicePack'
$null = New-Item -ItemType Directory -Force $voiceDest
$voiceFiles = @('TacticalSpeechEngine.dll', 'Microsoft.ML.OnnxRuntime.dll', 'onnxruntime.dll', 'onnxruntime_providers_shared.dll',
    'model.int8.onnx', 'party-voices.bin', 'tokens.txt', 'cmudict.dict', 'CMUdict-LICENSE.txt', 'NOTICE.txt',
    'Kokoro-LICENSE.txt', 'Kokoro-sources.json', 'OnnxRuntime-LICENSE.txt', 'OnnxRuntime-ThirdPartyNotices.txt')
if (Get-ChildItem -Force -LiteralPath $voiceDest | Where-Object { $_.PSIsContainer -or $_.Name -notin $voiceFiles }) {
    throw 'VoicePack contains unexpected files.'
}
foreach ($name in $voiceFiles) {
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot "artifacts/offline-speech-pack/$name") -Destination $voiceDest -Force
}
$version = (Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot 'TacticalRequests.json') | ConvertFrom-Json).version
$archive = Join-Path $OutputDirectory "TacticalRequests-$version.zip"
Compress-Archive -LiteralPath $package -DestinationPath $archive -Force
Get-FileHash -Algorithm SHA256 -LiteralPath $archive






