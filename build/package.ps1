<#
.SYNOPSIS
    Construit l'installateur de Haayaa : publication autonome (win-x64) puis paquet Velopack.

.DESCRIPTION
    Produit dans artifacts\Releases (par défaut) :
      HaayaaApp-win-Setup.exe       installateur (pour l'utilisateur courant, sans droits administrateur)
      HaayaaApp-win-Portable.zip    version portable
      HaayaaApp-<version>-full.nupkg, releases.win.json, assets.win.json   fichiers des mises à jour
    Si le dossier contient déjà la version précédente, un paquet différentiel (-delta.nupkg) est ajouté.
    La publication automatique (.github/workflows/release.yml) utilise ce même script.

.PARAMETER Version
    Version à produire : x.y.z ou x.y.z-suffixe. Par défaut, celle de Directory.Build.props.

.PARAMETER Clean
    Vide d'abord le dossier de sortie (pour reconstruire une version déjà produite).

.EXAMPLE
    ./build/package.ps1

.EXAMPLE
    ./build/package.ps1 -Version 0.2.0 -Clean
#>
[CmdletBinding()]
param(
    [string] $Version,
    [string] $OutputDir = 'artifacts/Releases',
    [switch] $Clean
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

function Invoke-Step([string] $Name, [scriptblock] $Command) {
    Write-Host "==> $Name" -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Name : échec (code $LASTEXITCODE)"
    }
}

Push-Location $root
try {
    if (-not $Version) {
        $Version = ([xml](Get-Content -Raw 'Directory.Build.props')).Project.PropertyGroup.Version |
            Where-Object { $_ } | Select-Object -First 1
    }
    if ($Version -notmatch '^\d+\.\d+\.\d+(-[0-9A-Za-z][0-9A-Za-z.-]*)?$') {
        throw "Version invalide : '$Version' (attendu : x.y.z ou x.y.z-suffixe)"
    }

    # Notes de version (texte de la publication GitHub) : docs/versions/<version>.md, si le fichier existe.
    $notes = Join-Path $root "docs/versions/$Version.md"
    $notesArgs = if (Test-Path $notes) { @('--releaseNotes', $notes) } else { @() }

    $publishDir = Join-Path $root 'artifacts/publish'
    if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
    if ($Clean -and (Test-Path $OutputDir)) { Remove-Item $OutputDir -Recurse -Force }

    Invoke-Step 'Outils (vpk)' { dotnet tool restore }
    Invoke-Step "Publication de la version $Version" {
        dotnet publish src/App.Host/App.Host.csproj -c Release -o $publishDir "-p:Version=$Version"
    }
    Invoke-Step 'Paquet Velopack' {
        dotnet vpk pack `
            --packId HaayaaApp `
            --packVersion $Version `
            --packTitle Haayaa `
            --packAuthors Haayaa `
            --packDir $publishDir `
            --mainExe Haayaa.exe `
            --icon src/App.Host/Assets/app.ico `
            --framework webview2 `
            --runtime win-x64 `
            --outputDir $OutputDir `
            @notesArgs
    }

    Write-Host "Paquet prêt : $(Resolve-Path $OutputDir)" -ForegroundColor Green
    Get-ChildItem $OutputDir -File |
        Format-Table Name, @{ Name = 'Taille (Mo)'; Expression = { [math]::Round($_.Length / 1MB, 1) } } -AutoSize
}
finally {
    Pop-Location
}
