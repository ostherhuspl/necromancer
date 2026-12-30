[CmdletBinding()]
param(
    [ValidatePattern('^[0-9a-f]{40}$')][string]$Revision,
    [ValidatePattern('^\d+\.\d+\.\d+\.0$')][string]$PackageVersion = '1.0.0.0',
    [string]$StoreIdentityName,
    [string]$StorePublisher,
    [string]$StorePublisherDisplayName
)
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$version = '1.0.0-rc.3'
$runtimeVersion = '10.0.16'
$presentMonName = 'PresentMon-2.6.1-x64.exe'
$presentMonSha = '809c339627136cb618b1c702a330045614d90bed42a9a4c74f0d817d8142845a'
$store = $StoreIdentityName -or $StorePublisher -or $StorePublisherDisplayName
if ($store -and (-not $StoreIdentityName -or -not $StorePublisher -or -not $StorePublisherDisplayName)) {
    throw 'Supply all three Partner Center identity fields when creating a Store staging package.'
}
if ($store -and ($StoreIdentityName -eq 'Necromancer.HardwareAcceptance' -or
    $StorePublisher -match 'OID\.2\.25\.311729368913984317654407730594956997722')) {
    throw 'The acceptance identity cannot be used for a Store package.'
}
if (-not $Revision) {
    $Revision = (git rev-parse HEAD)
    if ($LASTEXITCODE -ne 0) { throw 'A source revision is required.' }
}

$artifacts = Join-Path (Get-Location) 'artifacts'
$portable = Join-Path $artifacts 'portable'
$acceptance = Join-Path $artifacts 'acceptance'
$stage = Join-Path $artifacts 'msix-stage'
$verified = Join-Path $artifacts 'msix-verified'
foreach ($folder in @($portable, $acceptance, $stage, $verified)) {
    if (Test-Path -LiteralPath $folder) { Remove-Item -LiteralPath $folder -Recurse -Force }
}
New-Item -ItemType Directory -Force -Path "$portable\tools", "$portable\notices", $acceptance, $stage | Out-Null

dotnet publish desktop/Necromancer.csproj -c Release -r win-x64 --self-contained true `
    -p:RuntimeFrameworkVersion=$runtimeVersion -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:ContinuousIntegrationBuild=true -p:TreatWarningsAsErrors=true -p:DebugType=none -o $portable
if ($LASTEXITCODE -ne 0) { throw 'Desktop publish failed.' }

$presentMon = Join-Path "$portable\tools" $presentMonName
Invoke-WebRequest -UseBasicParsing -Uri "https://github.com/GameTechDev/PresentMon/releases/download/v2.6.1/$presentMonName" -OutFile $presentMon
if ((Get-FileHash -LiteralPath $presentMon -Algorithm SHA256).Hash -ne $presentMonSha) {
    throw 'The PresentMon download did not match the pinned SHA-256.'
}
# Console help validates the shipped executable and flags without requesting ETW access.
$helpInfo = [System.Diagnostics.ProcessStartInfo]::new($presentMon, '--help')
$helpInfo.UseShellExecute = $false
$helpInfo.CreateNoWindow = $true
$helpInfo.RedirectStandardOutput = $true
$helpInfo.RedirectStandardError = $true
$help = [System.Diagnostics.Process]::Start($helpInfo)
try {
    $outTask = $help.StandardOutput.ReadToEndAsync()
    $errTask = $help.StandardError.ReadToEndAsync()
    if (-not $help.WaitForExit(15000)) { $help.Kill(); throw 'PresentMon help timed out.' }
    $helpText = $outTask.GetAwaiter().GetResult() + $errTask.GetAwaiter().GetResult()
} finally { $help.Dispose() }
foreach ($flag in @('--qpc_time','--v2_metrics','--process_id','--timed','--terminate_after_timed','--session_name','--terminate_existing_session')) {
    if (-not $helpText.Contains($flag)) { throw "PresentMon help did not advertise $flag." }
}

$globalPackages = (& dotnet nuget locals global-packages --list).Split(':', 2)[1].Trim()
if ($LASTEXITCODE -ne 0) { throw 'Cannot locate the downloaded .NET runtime packages.' }
$core = Join-Path $globalPackages "microsoft.netcore.app.runtime.win-x64\$runtimeVersion"
$desktop = Join-Path $globalPackages "microsoft.windowsdesktop.app.runtime.win-x64\$runtimeVersion"
Copy-Item "$core\LICENSE.TXT" "$portable\notices\dotnet-runtime-LICENSE.txt"
Copy-Item "$core\THIRD-PARTY-NOTICES.TXT" "$portable\notices\dotnet-runtime-THIRD-PARTY-NOTICES.txt"
Copy-Item "$desktop\LICENSE" "$portable\notices\windowsdesktop-LICENSE.txt"
Copy-Item 'packaging\notices\*' "$portable\notices"
Copy-Item 'PRIVACY.md','THIRD_PARTY_NOTICES.md','HARDWARE_ACCEPTANCE.md' $portable
@("Necromancer $version", "Source revision: $Revision", "Runtime: .NET $runtimeVersion", "PresentMon: $presentMonName", "PresentMon SHA-256: $presentMonSha") |
    Set-Content -Encoding ASCII "$portable\BUILD.txt"

Copy-Item "$portable\*" $stage -Recurse
Add-Type -AssemblyName System.Drawing
Add-Type -AssemblyName System.IO.Compression.FileSystem
New-Item -ItemType Directory "$stage\Assets" | Out-Null
$white = [System.Drawing.Brushes]::White
$accent = [System.Drawing.SolidBrush]::new([System.Drawing.Color]::FromArgb(203, 181, 255))
foreach ($asset in @{ StoreLogo = 50; Square44x44Logo = 44; Square150x150Logo = 150 }.GetEnumerator()) {
    $size = [int]$asset.Value
    $bitmap = [System.Drawing.Bitmap]::new($size, $size)
    $graphics = [System.Drawing.Graphics]::FromImage($bitmap)
    try {
        $graphics.Clear([System.Drawing.Color]::FromArgb(21, 21, 30))
        $graphics.FillRectangle($accent, [int]($size * .14), [int]($size * .24), [int]($size * .11), [int]($size * .52))
        $graphics.FillRectangle($white, [int]($size * .34), [int]($size * .48), [int]($size * .11), [int]($size * .28))
        $graphics.FillRectangle($accent, [int]($size * .54), [int]($size * .34), [int]($size * .11), [int]($size * .42))
        $graphics.FillRectangle($white, [int]($size * .74), [int]($size * .19), [int]($size * .11), [int]($size * .57))
        $bitmap.Save((Join-Path "$stage\Assets" ($asset.Key + '.png')), [System.Drawing.Imaging.ImageFormat]::Png)
    } finally {
        $graphics.Dispose()
        $bitmap.Dispose()
    }
}
$accent.Dispose()

[xml]$manifest = Get-Content 'packaging\AppxManifest.xml'
if ($store) {
    $manifest.Package.Identity.Version = $PackageVersion
    $manifest.Package.Identity.Name = $StoreIdentityName
    $manifest.Package.Identity.Publisher = $StorePublisher
    $manifest.Package.Properties.PublisherDisplayName = $StorePublisherDisplayName
    $packageName = "Necromancer-$PackageVersion-Store-Staging-x64.msix"
} else {
    $packageName = "Necromancer-$version-Acceptance-x64.msix"
}
$manifest.Save("$stage\AppxManifest.xml")
$kitPath = Join-Path ${env:ProgramFiles(x86)} 'Windows Kits\10\bin'
$makeAppx = Get-ChildItem -LiteralPath $kitPath -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' } |
    Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'x64\makeappx.exe' } |
    Where-Object { Test-Path -LiteralPath $_ } |
    Select-Object -First 1
if (-not $makeAppx) { throw 'Windows SDK MakeAppx.exe was not found.' }
$package = Join-Path $acceptance $packageName
& $makeAppx pack /d $stage /p $package /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx pack failed.' }
if (-not $store) {
    $signTool = Join-Path (Split-Path $makeAppx) 'signtool.exe'
    if (-not (Test-Path -LiteralPath $signTool)) { throw 'Windows SDK SignTool.exe was not found.' }
    $certificate = New-SelfSignedCertificate -Type Custom -KeyUsage DigitalSignature `
        -CertStoreLocation 'Cert:\CurrentUser\My' -Subject $manifest.Package.Identity.Publisher `
        -FriendlyName "Necromancer $version Acceptance (test only)" -HashAlgorithm SHA256 `
        -KeyAlgorithm RSA -KeyLength 3072 -KeyExportPolicy NonExportable -NotAfter (Get-Date).AddDays(45) `
        -TextExtension @('2.5.29.37={text}1.3.6.1.5.5.7.3.3', '2.5.29.19={text}')
    try {
        & $signTool sign /fd SHA256 /s My /sha1 $certificate.Thumbprint $package
        if ($LASTEXITCODE -ne 0) { throw 'Signing the acceptance package failed.' }
        Export-Certificate -Cert $certificate -FilePath "$acceptance\Necromancer-$version-Acceptance.cer" | Out-Null
        Write-Host "Acceptance certificate thumbprint: $($certificate.Thumbprint)"
        Copy-Item 'HARDWARE_ACCEPTANCE.md' $acceptance
    } finally {
        Remove-Item -LiteralPath "Cert:\CurrentUser\My\$($certificate.Thumbprint)" -DeleteKey
    }
}
& $makeAppx unpack /p $package /d $verified /o
if ($LASTEXITCODE -ne 0) { throw 'MakeAppx unpack failed.' }
if ((Get-FileHash -LiteralPath "$verified\tools\$presentMonName").Hash -ne $presentMonSha) {
    throw 'PresentMon in the unpacked MSIX differs from the verified release asset.'
}
if ((Get-FileHash -LiteralPath "$verified\Necromancer.exe").Hash -ne (Get-FileHash -LiteralPath "$portable\Necromancer.exe").Hash) {
    throw 'MSIX executable differs from the portable build.'
}
$zip = Join-Path $acceptance "Necromancer-$version-Portable-x64.zip"
[System.IO.Compression.ZipFile]::CreateFromDirectory($portable, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
Get-ChildItem -File $acceptance | Sort-Object Name | ForEach-Object {
    "{0}  {1}" -f (Get-FileHash -LiteralPath $_.FullName).Hash.ToLowerInvariant(), $_.Name
} | Set-Content -Encoding ASCII "$acceptance\SHA256SUMS.txt"
