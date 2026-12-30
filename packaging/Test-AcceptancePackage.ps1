[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+-rc\.\d+$')][string]$Version)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$baseName = "Necromancer-$Version-Acceptance"
$certificatePath = (Resolve-Path "artifacts\acceptance\$baseName.cer").Path
$packagePath = (Resolve-Path "artifacts\acceptance\$baseName-x64.msix").Path
$expected = [System.Security.Cryptography.X509Certificates.X509Certificate2]::new($certificatePath)
$expectedPublisher = 'CN=Necromancer Acceptance'
$packageName = 'Necromancer.HardwareAcceptance'
$store = 'Cert:\LocalMachine\TrustedPeople'
$certificateEntry = Join-Path $store $expected.Thumbprint

if ($expected.Subject -ne $expectedPublisher -or $expected.HasPrivateKey) {
    throw 'The acceptance certificate is not the expected public leaf certificate.'
}
if ((Test-Path -LiteralPath $certificateEntry) -or (Get-AppxPackage -Name $packageName)) {
    throw 'Run this deployment test on a clean Windows runner.'
}

try {
    Import-Certificate -FilePath $certificatePath -CertStoreLocation $store | Out-Null
    Add-AppxPackage -Path $packagePath
    $registered = Get-AppxPackage -Name $packageName
    if (-not $registered -or $registered.Publisher -ne $expectedPublisher -or $registered.Status -ne 'Ok') {
        throw 'Windows did not register the signed acceptance package with the expected publisher.'
    }
    $manifest = Get-AppxPackageManifest -Package $registered.PackageFullName
    $entry = $manifest.Package.Applications.Application
    if ($entry.Id -ne 'Necromancer' -or $entry.Executable -ne 'Necromancer.exe' -or
        $entry.EntryPoint -ne 'Windows.FullTrustApplication') {
        throw 'The installed package does not register the expected executable activation.'
    }
    Write-Host "Windows registered $($registered.PackageFullName) with status $($registered.Status)."
    Get-Content 'artifacts\acceptance\SHA256SUMS.txt'
} finally {
    try {
        Get-AppxPackage -Name $packageName | ForEach-Object { Remove-AppxPackage -Package $_.PackageFullName }
    } finally {
        if (Test-Path -LiteralPath $certificateEntry) { Remove-Item -LiteralPath $certificateEntry }
        $expected.Dispose()
    }
}
