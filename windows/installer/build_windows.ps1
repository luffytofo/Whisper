$ErrorActionPreference = "Stop"

$ScriptDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$WindowsDir = Split-Path -Parent $ScriptDir
$RepoRoot = Split-Path -Parent $WindowsDir

$AppVersion = if ($env:APP_VERSION -and $env:APP_VERSION.Trim().Length -gt 0) {
    $env:APP_VERSION.Trim()
} else {
    "1.3.0"
}

$DistDir = Join-Path $RepoRoot "dist"
$PublishDir = Join-Path $DistDir "win-x64"
$PortableZip = Join-Path $DistDir "Whisper-Windows-x64-Portable.zip"
$SetupExe = Join-Path $DistDir "Whisper-Windows-x64-Setup.exe"
$SelfTestProj = Join-Path $WindowsDir "Whisper.SelfTest\Whisper.SelfTest.csproj"
$AppProj = Join-Path $WindowsDir "Whisper.App\Whisper.App.csproj"
$IssPath = Join-Path $ScriptDir "Whisper.iss"

function Write-Sha256File {
    param([string]$FilePath)
    $hash = (Get-FileHash -Path $FilePath -Algorithm SHA256).Hash.ToLowerInvariant()
    $name = Split-Path -Leaf $FilePath
    $outPath = "$FilePath.sha256"
    [System.IO.File]::WriteAllText($outPath, "$hash  $name`n", [System.Text.UTF8Encoding]::new($false))
    Write-Host "SHA-256: $hash  $name"
}

Write-Host "Running 9-stage Whisper.SelfTest (Release)..."
Push-Location $RepoRoot
try {
    & dotnet run --project $SelfTestProj -c Release
    if ($LASTEXITCODE -ne 0) {
        throw "Whisper.SelfTest failed with exit code $LASTEXITCODE"
    }

    if (Test-Path $PublishDir) {
        Remove-Item -Recurse -Force $PublishDir
    }
    New-Item -ItemType Directory -Force -Path $PublishDir | Out-Null

    Write-Host "Publishing self-contained single-file Whisper.exe (v$AppVersion, win-x64)..."
    & dotnet publish $AppProj `
        -c Release `
        -r win-x64 `
        --self-contained true `
        "-p:Version=$AppVersion" `
        "-p:PublishSingleFile=true" `
        "-p:IncludeNativeLibrariesForSelfExtract=true" `
        "-p:EnableCompressionInSingleFile=true" `
        "-p:DebugType=none" `
        "-p:DebugSymbols=false" `
        -o $PublishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE"
    }

    $PublishedExe = Join-Path $PublishDir "Whisper.exe"
    if (!(Test-Path $PublishedExe)) {
        throw "Expected single-file binary missing at $PublishedExe"
    }

    if (Test-Path $PortableZip) {
        Remove-Item -Force $PortableZip
    }
    Write-Host "Packaging Portable ZIP: $PortableZip"
    Compress-Archive -Path $PublishedExe -DestinationPath $PortableZip -CompressionLevel Optimal
    Write-Sha256File -FilePath $PortableZip

    # Locate Inno Setup 6 ISCC.exe
    $IsccCandidates = @(
        "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
        "C:\Program Files\Inno Setup 6\ISCC.exe"
    )
    $IsccPath = $IsccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $IsccPath) {
        $cmd = Get-Command iscc.exe -ErrorAction SilentlyContinue
        if ($cmd) { $IsccPath = $cmd.Source }
    }
    if (-not $IsccPath) {
        Write-Host "Inno Setup 6 not preinstalled; installing via Chocolatey..."
        & choco install innosetup -y --no-progress
        $IsccPath = $IsccCandidates | Where-Object { Test-Path $_ } | Select-Object -First 1
    }
    if (-not $IsccPath) {
        throw "Unable to locate Inno Setup 6 ISCC.exe"
    }

    $IsccDir = Split-Path -Parent $IsccPath
    $ChineseIsl = Join-Path $IsccDir "Languages\ChineseSimplified.isl"
    $IsccArgs = @("/DMyAppVersion=$AppVersion")
    if (Test-Path $ChineseIsl) {
        Write-Host "Found Inno Setup ChineseSimplified.isl"
        $IsccArgs += "/DHasChineseSimplified=1"
    }
    $IsccArgs += $IssPath

    Write-Host "Building Inno Setup installer: $SetupExe"
    & $IsccPath @IsccArgs
    if ($LASTEXITCODE -ne 0) {
        throw "ISCC.exe failed with exit code $LASTEXITCODE"
    }
    if (!(Test-Path $SetupExe)) {
        throw "Expected setup installer missing at $SetupExe"
    }
    Write-Sha256File -FilePath $SetupExe

    Write-Host "Windows build artifacts ready in $DistDir"
}
finally {
    Pop-Location
}
