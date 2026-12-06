# Tailwind publishes the checksums in the GitHub API for this release.
$ErrorActionPreference = 'Stop'
$version = 'v3.4.19'
$architecture = [System.Runtime.InteropServices.RuntimeInformation]::OSArchitecture

if ($architecture -ne [System.Runtime.InteropServices.Architecture]::X64) {
    throw "The Tailwind build supports x64 Windows and Linux. The committed CSS is available on other platforms."
}

if ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Windows)) {
    $asset = 'tailwindcss-windows-x64.exe'
    $sha256 = 'a15158c4c5e0e7a75f7229bfe4986fe7710d2edc468b6f96c8981f78ab211347'
} elseif ([System.Runtime.InteropServices.RuntimeInformation]::IsOSPlatform([System.Runtime.InteropServices.OSPlatform]::Linux)) {
    $asset = 'tailwindcss-linux-x64'
    $sha256 = '4af3198c015616ea7d6617974ec3d70d987ecc00c1ca8463b0a30fd65cc7c06e'
} else {
    throw 'The Tailwind build supports x64 Windows and Linux.'
}

$cache = Join-Path (Join-Path $PSScriptRoot '.bin') $version
$cli = Join-Path $cache $asset
if (-not (Test-Path -LiteralPath $cli -PathType Leaf)) {
    [void][IO.Directory]::CreateDirectory($cache)
    $download = "$cli.$([Guid]::NewGuid().ToString('N')).download"
    $releaseUrl = "https://github.com/tailwindlabs/tailwindcss/releases/download/$version/$asset"
    Invoke-WebRequest -Uri $releaseUrl -OutFile $download -UseBasicParsing
    if ((Get-FileHash -LiteralPath $download -Algorithm SHA256).Hash -ne $sha256) {
        throw "Tailwind download failed SHA-256 verification: $download"
    }

    Move-Item -LiteralPath $download -Destination $cli
}

if ((Get-FileHash -LiteralPath $cli -Algorithm SHA256).Hash -ne $sha256) {
    throw "Cached Tailwind CLI failed SHA-256 verification: $cli"
}

if ($asset -eq 'tailwindcss-linux-x64') {
    & chmod u+x $cli
    if ($LASTEXITCODE -ne 0) {
        throw "chmod failed with exit code $LASTEXITCODE."
    }
}

$project = Join-Path (Split-Path -Parent $PSScriptRoot) 'UniDocs'
$config = Join-Path $project 'Styles/tailwind.config.js'
$inputCss = Join-Path $project 'Styles/app.css'
$outputCss = Join-Path $project 'wwwroot/css/unidocs.css'

& $cli --config $config --input $inputCss --output $outputCss --minify
if ($LASTEXITCODE -ne 0) {
    throw "Tailwind CSS build failed with exit code $LASTEXITCODE."
}
