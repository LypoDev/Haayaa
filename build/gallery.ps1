<#
.SYNOPSIS
    Prépare la galerie de widgets : une archive par widget du dossier gallery/, et la liste que Haayaa télécharge.

.DESCRIPTION
    Produit dans le dossier de sortie :
      index.json                liste des widgets : manifeste, archive, taille et empreinte SHA-256
      <id>-<version>.zip        un widget, prêt à installer
    Une archive déjà présente n'est jamais modifiée : un widget dont les fichiers ont changé doit changer de version,
    sinon le script s'arrête. Les archives des anciennes versions sont conservées.
    Le flux .github/workflows/gallery.yml utilise ce script à chaque envoi sur main et publie le résultat.

.EXAMPLE
    ./build/gallery.ps1
    Prépare la galerie dans artifacts/gallery. Pour l'essayer : Haayaa.exe --gallery artifacts/gallery
#>
[CmdletBinding()]
param(
    [string] $OutputDir = 'artifacts/gallery'
)

$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

$root = Split-Path -Parent $PSScriptRoot
if (-not [System.IO.Path]::IsPathRooted($OutputDir)) { $OutputDir = Join-Path $root $OutputDir }
New-Item -ItemType Directory -Force $OutputDir | Out-Null

# Chemin dans le widget (« images/logo.svg ») et contenu de chaque fichier d'un dossier, ou d'une archive publiée.
function Get-FolderFiles([string] $Folder) {
    $files = [ordered]@{}
    $base = (Resolve-Path -LiteralPath $Folder).Path.TrimEnd('\', '/')
    foreach ($file in Get-ChildItem -LiteralPath $Folder -File -Recurse | Sort-Object FullName) {
        $files[$file.FullName.Substring($base.Length + 1).Replace('\', '/')] = [System.IO.File]::ReadAllBytes($file.FullName)
    }
    return $files
}

function Get-ArchiveFiles([string] $Path) {
    $files = [ordered]@{}
    $archive = [System.IO.Compression.ZipFile]::OpenRead($Path)
    try {
        foreach ($entry in $archive.Entries) {
            $stream = $entry.Open()
            $buffer = New-Object System.IO.MemoryStream
            $stream.CopyTo($buffer)
            $stream.Dispose()
            $files[$entry.FullName] = $buffer.ToArray()
        }
    }
    finally { $archive.Dispose() }
    return $files
}

function Test-SameFiles($Left, $Right) {
    if ($Left.Count -ne $Right.Count) { return $false }
    foreach ($name in $Left.Keys) {
        if (-not $Right.Contains($name) -or [Convert]::ToBase64String($Left[$name]) -ne [Convert]::ToBase64String($Right[$name])) { return $false }
    }
    return $true
}

function New-Archive([string] $Path, $Files) {
    $archive = [System.IO.Compression.ZipFile]::Open($Path, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($name in $Files.Keys) {
            $stream = $archive.CreateEntry($name, [System.IO.Compression.CompressionLevel]::Optimal).Open()
            $stream.Write($Files[$name], 0, $Files[$name].Length)
            $stream.Dispose()
        }
    }
    finally { $archive.Dispose() }
}

$widgets = foreach ($folder in Get-ChildItem -LiteralPath (Join-Path $root 'gallery') -Directory | Sort-Object Name) {
    $manifestPath = Join-Path $folder.FullName 'manifest.json'
    if (-not (Test-Path -LiteralPath $manifestPath)) { throw "gallery/$($folder.Name) : manifest.json manquant" }
    $manifest = [System.IO.File]::ReadAllText($manifestPath) | ConvertFrom-Json
    $name = "$($manifest.id)-$($manifest.version).zip"
    if ($name -notmatch '^[a-z0-9][a-z0-9._-]*-\d+\.\d+(\.\d+)?([-+][0-9A-Za-z.-]+)?\.zip$') { throw "gallery/$($folder.Name) : identifiant ou version invalide" }

    $files = Get-FolderFiles $folder.FullName
    $path = Join-Path $OutputDir $name
    if (-not (Test-Path -LiteralPath $path)) {
        New-Archive $path $files
        Write-Host "+ $name"
    }
    elseif (-not (Test-SameFiles $files (Get-ArchiveFiles $path))) {
        throw "gallery/$($folder.Name) : la version $($manifest.version) est déjà publiée avec un autre contenu. Augmentez « version » dans son manifest.json."
    }
    else {
        Write-Host "= $name"
    }

    [ordered]@{
        manifest = $manifest
        package  = $name
        size     = (Get-Item -LiteralPath $path).Length
        sha256   = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash.ToLowerInvariant()
    }
}

$index = [ordered]@{ format = 1; widgets = @($widgets) } | ConvertTo-Json -Depth 20
[System.IO.File]::WriteAllText((Join-Path $OutputDir 'index.json'), $index, (New-Object System.Text.UTF8Encoding($false)))
Write-Host "$(@($widgets).Count) widget(s) dans $OutputDir"
