param([switch]$Offline, [string]$ModelHost = 'https://huggingface.co')
$ErrorActionPreference = 'Stop'
$cache = Join-Path $PSScriptRoot 'artifacts'
$source = Join-Path $cache 'kokoro-1.1-source'
$pack = Join-Path $cache 'offline-speech-pack'
$originals = Join-Path $source 'hexgrad'
$manifestPath = Join-Path $PSScriptRoot 'Speech/Kokoro-sources.json'
$sources = Get-Content -Raw -Encoding UTF8 -LiteralPath $manifestPath | ConvertFrom-Json
$null = New-Item -ItemType Directory -Force $source, $pack, $originals

function Get-VerifiedFile($path, $url, $sha) {
    if ((Test-Path -LiteralPath $path -PathType Leaf) -and (Get-FileHash -LiteralPath $path).Hash -eq $sha) { return }
    if ($Offline) { throw "Missing verified build input: $path" }
    $temp = $path + '.downloading'
    Invoke-WebRequest -Uri $url -OutFile $temp
    if ((Get-FileHash -LiteralPath $temp).Hash -ne $sha) { throw "Download did not match the pinned SHA-256: $url" }
    Move-Item -LiteralPath $temp -Destination $path -Force
}
$convertedUrl = "$ModelHost/$($sources.conversion.repository)/resolve/$($sources.conversion.revision)"
foreach ($file in $sources.conversion.filesSha256.PSObject.Properties) {
    $name = $file.Name
    if ($name -eq 'LICENSE') {
        $path = Join-Path $PSScriptRoot 'Speech/Kokoro-LICENSE.txt'
        if ((Get-FileHash -LiteralPath $path).Hash -ne $file.Value) { throw 'Bundled Kokoro license differs from the pinned upstream copy.' }
    } else {
        $path = Join-Path $source $name
        Get-VerifiedFile $path "$convertedUrl/$name" $file.Value
    }
    if ($name -eq $sources.deliveryModel.file) {
        $destination = Join-Path $pack $name
        if (-not (Test-Path -LiteralPath $destination -PathType Leaf) -or (Get-FileHash -LiteralPath $destination).Hash -ne $sources.deliveryModel.sha256) {
            & python (Join-Path $PSScriptRoot $sources.deliveryModel.buildScript) $path $destination
            if ($LASTEXITCODE -ne 0) { throw 'Kokoro delivery graph build failed.' }
        }
        if ((Get-FileHash -LiteralPath $destination).Hash -ne $sources.deliveryModel.sha256) { throw 'Packaged Kokoro model differs from the pinned delivery graph.' }
    } else {
        Copy-Item -LiteralPath $path -Destination $pack -Force
    }
}

Add-Type -AssemblyName System.IO.Compression.FileSystem
$originalUrl = "$ModelHost/$($sources.original.repository)/resolve/$($sources.original.revision)"
$card = $sources.original.modelCard
$cardPath = Join-Path $originals $card
Get-VerifiedFile $cardPath "$originalUrl/$card" $sources.original.modelCardSha256
if ($sources.original.license -cne 'Apache-2.0' -or -not (Select-String -Quiet -CaseSensitive -LiteralPath $cardPath -Pattern '^license: apache-2\.0\s*$')) {
    throw 'The pinned Kokoro model card does not declare Apache-2.0.'
}
if (($sources.voices.seat -join ',') -ne '1,2,3,4') { throw 'Expected one Kokoro preset per party seat, in order.' }
$bank = [IO.MemoryStream]::new()
try {
    foreach ($voice in $sources.voices) {
        $path = Join-Path $originals ([IO.Path]::GetFileName($voice.source))
        Get-VerifiedFile $path "$originalUrl/$($voice.source)" $voice.sourceSha256
        # Read just the raw tensor storage from the publisher's ZIP. No PyTorch deserialization is needed.
        $zip = [IO.Compression.ZipFile]::OpenRead($path)
        try {
            $entry = $zip.GetEntry($voice.tensorEntry)
            if ($null -eq $entry -or $entry.Length -ne 510 * 256 * 4) { throw "Invalid Kokoro tensor for $($voice.preset)." }
            $stream = $entry.Open()
            try { $hash = (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash } finally { $stream.Dispose() }
            if ($hash -ne $voice.tensorSha256) { throw "Kokoro tensor mismatch for seat $($voice.seat) ($($voice.preset))." }
            $stream = $entry.Open()
            try { $stream.CopyTo($bank) } finally { $stream.Dispose() }
        } finally { $zip.Dispose() }
    }
    $bank.Position = 0
    if ((Get-FileHash -InputStream $bank -Algorithm SHA256).Hash -ne $sources.bank.sha256) { throw 'Kokoro party bank mismatch.' }
    [IO.File]::WriteAllBytes((Join-Path $pack $sources.bank.file), $bank.ToArray())
} finally { $bank.Dispose() }
Copy-Item -LiteralPath $manifestPath, (Join-Path $PSScriptRoot 'Speech/NOTICE.txt') -Destination $pack -Force

$cmu = Join-Path $cache 'cmudict-1.1.3-py3-none-any.whl'
Get-VerifiedFile $cmu 'https://files.pythonhosted.org/packages/fe/1c/580ae2d5b3eef081305b4b8bd89f7e7945c4d6351c10069ecd2590da1310/cmudict-1.1.3-py3-none-any.whl' 'e4d421341bf9fa774bcded8e7d6c5d73a1bf8f88edbe129207713850abac4995'
$archive = [IO.Compression.ZipFile]::OpenRead($cmu)
try {
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('cmudict/data/cmudict.dict'), (Join-Path $pack 'cmudict.dict'), $true)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry('cmudict/data/LICENSE'), (Join-Path $pack 'CMUdict-LICENSE.txt'), $true)
} finally { $archive.Dispose() }
function Copy-NuGetAssets($id, $sha, $entries) {
    $version = '1.23.2'
    $path = Join-Path $cache "$id-$version.nupkg"
    Get-VerifiedFile $path "https://api.nuget.org/v3-flatcontainer/$id/$version/$id.$version.nupkg" $sha
    $zip = [IO.Compression.ZipFile]::OpenRead($path)
    try {
        foreach ($entry in $entries.Keys) {
            [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry($entry), (Join-Path $pack $entries[$entry]), $true)
        }
    } finally { $zip.Dispose() }
}
Copy-NuGetAssets 'microsoft.ml.onnxruntime.managed' '6e29d09318b9ec1a3207fd97fe0dfebfcccec15b936c85bdff2f6c8080e91836' @{
    'lib/netstandard2.0/Microsoft.ML.OnnxRuntime.dll' = 'Microsoft.ML.OnnxRuntime.dll'
}
Copy-NuGetAssets 'microsoft.ml.onnxruntime' '25fe172f7fcdf34f2b5b02c8b997f6b88abc282956849d4af4335af23d0c4e4a' @{
    'runtimes/win-x64/native/onnxruntime.dll' = 'onnxruntime.dll'
    'runtimes/win-x64/native/onnxruntime_providers_shared.dll' = 'onnxruntime_providers_shared.dll'
    'LICENSE' = 'OnnxRuntime-LICENSE.txt'
    'ThirdPartyNotices.txt' = 'OnnxRuntime-ThirdPartyNotices.txt'
}
dotnet build (Join-Path $PSScriptRoot 'Speech/OfflineSpeech.csproj') -c Release --nologo -m:1
if ($LASTEXITCODE -ne 0) { throw 'Offline speech engine build failed.' }
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Speech/bin/Release/net9.0/TacticalSpeechEngine.dll') -Destination $pack -Force
