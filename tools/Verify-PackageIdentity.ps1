[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$PackagePath,
    [Parameter(Mandatory = $true)][ValidateSet('Store', 'Sideload')][string]$Flavor
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem

$expectedName = 'CanghaiDragon.UWP'
$expectedDisplayName = '番组计划UWP'
$expectedPublisherDisplayName = 'CanghaiDragon'
if ($Flavor -eq 'Store') {
    $expectedPublisher = 'CN=3BBB07F5-01F9-4CAF-B0A8-4C7B44B1348B'
    $expectedPhone = 'fca565a4-fdf4-42cb-9878-ed55dd598d56'
} else {
    $expectedPublisher = 'CN=dufu2'
    $expectedPhone = 'dbc2bccd-638b-48f0-a662-b1f9b2b384f1'
}

$script:manifestCount = 0
$script:packageManifestCount = 0
$script:failures = New-Object System.Collections.Generic.List[string]

function Test-PackageArchive([System.IO.Stream]$Stream, [string]$Label, [int]$Depth) {
    if ($Depth -gt 4) { throw "Nested package depth exceeded: $Label" }
    $archive = [System.IO.Compression.ZipArchive]::new($Stream, [System.IO.Compression.ZipArchiveMode]::Read, $true)
    try {
        foreach ($entry in $archive.Entries) {
            $entryName = $entry.FullName.Replace('\', '/')
            if ($entryName -ieq 'AppxManifest.xml' -or $entryName -ieq 'AppxMetadata/AppxBundleManifest.xml') {
                $entryStream = $entry.Open()
                try {
                    $document = New-Object System.Xml.XmlDocument
                    $document.XmlResolver = $null
                    $document.Load($entryStream)
                } finally { $entryStream.Dispose() }

                $identity = $document.SelectSingleNode("/*/*[local-name()='Identity']")
                if ($null -eq $identity) { throw "Missing identity: $Label!/$entryName" }
                $script:manifestCount++
                $actualName = $identity.GetAttribute('Name')
                $actualPublisher = $identity.GetAttribute('Publisher')
                Write-Host "Manifest: $Label!/$entryName"
                Write-Host "  Name: $actualName"
                Write-Host "  Publisher: $actualPublisher"
                if ($actualName -cne $expectedName -or $actualPublisher -cne $expectedPublisher) {
                    $script:failures.Add("Unexpected identity in $Label!/$entryName")
                }

                if ($entryName -ieq 'AppxManifest.xml') {
                    $resourcePackage = $document.SelectSingleNode("/*/*[local-name()='Properties']/*[local-name()='ResourcePackage']")
                    if ($resourcePackage -and $resourcePackage.InnerText -ieq 'true') {
                        Write-Host '  Resource package: identity checked; display name and phone identity are not required.'
                        continue
                    }
                    $script:packageManifestCount++
                    $display = $document.SelectSingleNode("/*/*[local-name()='Properties']/*[local-name()='DisplayName']")
                    $publisherDisplay = $document.SelectSingleNode("/*/*[local-name()='Properties']/*[local-name()='PublisherDisplayName']")
                    $phone = $document.SelectSingleNode("/*/*[local-name()='PhoneIdentity']")
                    $displayText = if ($display) { $display.InnerText } else { '' }
                    $publisherText = if ($publisherDisplay) { $publisherDisplay.InnerText } else { '' }
                    $phoneText = if ($phone) { $phone.GetAttribute('PhoneProductId') } else { '' }
                    Write-Host "  DisplayName: $displayText"
                    Write-Host "  PublisherDisplayName: $publisherText"
                    Write-Host "  PhoneProductId: $phoneText"
                    if ($displayText -cne $expectedDisplayName -or $publisherText -cne $expectedPublisherDisplayName -or $phoneText -ine $expectedPhone) {
                        $script:failures.Add("Unexpected display name or phone identity in $Label!/$entryName")
                    }
                    Write-Host "  Signature file present: $($null -ne $archive.GetEntry('AppxSignature.p7x'))"
                }
            } elseif ($entryName -match '\.(appx|msix|appxbundle|msixbundle)$') {
                $nested = New-Object System.IO.MemoryStream
                $entryStream = $entry.Open()
                try { $entryStream.CopyTo($nested) } finally { $entryStream.Dispose() }
                try {
                    $nested.Position = 0
                    Test-PackageArchive $nested "$Label!/$entryName" ($Depth + 1)
                } finally { $nested.Dispose() }
            }
        }
    } finally { $archive.Dispose() }
}

$path = (Resolve-Path -LiteralPath $PackagePath).ProviderPath
$stream = [System.IO.File]::OpenRead($path)
try { Test-PackageArchive $stream $path 0 } finally { $stream.Dispose() }
if ($script:manifestCount -eq 0 -or $script:packageManifestCount -eq 0) {
    throw 'No application package manifest was found inside the supplied file.'
}
if ($script:failures.Count -gt 0) { throw ($script:failures -join "`n") }
Write-Host "Verified $script:packageManifestCount application package manifest(s) for $Flavor."
Write-Host 'Signature-file presence is not a cryptographic signature or trust validation.'
